using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using KassenBlick.Core.Banking;
using KassenBlick.Core.Models;
using Microsoft.Win32;

namespace KassenBlick.UI;

public partial class MainWindow
{
    private async void ListAttachments_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ListAttachments.SelectedItem is not ReceiptAttachment att) return;
        await AppSession.RefreshStorageTokenIfNeededAsync();
        byte[] data = await AppSession.Storage!.ReadFileBytesAsync(att.RelativeFilePath);
        string tempFile = Path.Combine(Path.GetTempPath(), Path.GetFileName(att.RelativeFilePath));
        await File.WriteAllBytesAsync(tempFile, data);
        Process.Start(new ProcessStartInfo(tempFile) { UseShellExecute = true });
    }

    private void BtnAddAccount_Click(object sender, RoutedEventArgs e)
    {
        var setup = new BankSetupWindow { Owner = this };
        if (setup.ShowDialog() == true)
            ReloadAccounts();
    }
    private async void BtnNewManualBooking_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedAccount == null || _selectedAccount.IsAutomaticSync)
            return;

        var dlg = new ManualBookingWindow(_selectedAccount) { Owner = this };
        if (dlg.ShowDialog() == true && dlg.WasSaved)
        {
            UpdateSyncStatusBar();
            ReloadAccounts();
            await RefreshReceiptCountersAsync();
            TxtStatusBar.Text = $"Manuelle Buchung in '{_selectedAccount.DisplayName}' gespeichert.";
        }
    }

    private async void BtnRemoveAccount_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedAccount == null) return;
        if (MessageBox.Show($"Konto '{_selectedAccount.DisplayName}' wirklich entfernen?",
            "Konto entfernen", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        _selectedAccount.IsActive = false;
        AppSession.Repo!.UpsertBankAccount(_selectedAccount, AppSession.CurrentActor);
        AppSession.Vault.LockOrClearBankPin(_selectedAccount.Blz);
        await AppSession.Sync!.PushAfterSaveAsync();

        _selectedAccount = null;
        GridTransactions.ItemsSource = null;
        TxtAccountBalance.Text = "Saldo: 0,00 EUR";
        ReloadAccounts();
        TxtStatusBar.Text = "Konto wurde entfernt.";
    }

    private async void BtnSyncBank_Click(object sender, RoutedEventArgs e)
    {
        var allGiroAccounts = AppSession.Repo!.GetAllBankAccounts()
            .Where(a => a.IsAutomaticSync && !string.IsNullOrWhiteSpace(a.Blz))
            .ToList();

        if (allGiroAccounts.Count == 0)
        {
            MessageBox.Show("Es ist noch kein Bankkonto für den Online-Abruf eingerichtet.", "Hinweis", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        // Pro Bank (BLZ) gruppieren: z.B. Gruppe 1 = Volksbank (3 Konten), Gruppe 2 = Sparkasse (2 Konten)
        var bankGroups = allGiroAccounts
            .GroupBy(a => a.Blz.Trim())
            .Select(g => new
            {
                Blz = g.Key,
                BankName = g.First().BankName,
                Accounts = g.ToList(),
                CredStatus = AppSession.Vault.GetLocalBankLoginStatus(g.Key)
            })
            .ToList();

        int totalImported = 0;
        var combinedDebugLog = new System.Text.StringBuilder();

        foreach (var group in bankGroups)
        {
            var credStatus = group.CredStatus;

            // Falls für diese Bank (BLZ) auf diesem PC kein Zugang hinterlegt ist -> fragen; "Nein" überspringt nur diese Bank!
            if (credStatus.State == KassenBlick.Core.Security.BankCredentialState.NotConfigured)
            {
                var res = MessageBox.Show(
                    $"Auf diesem PC ist noch kein Online-Banking-Zugang für '{group.BankName}' (BLZ {group.Blz}, {group.Accounts.Count} Konten) hinterlegt.\n\nMöchtest du diesen Zugang jetzt einrichten?",
                    $"Banking-Zugang ({group.BankName})",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);

                if (res != MessageBoxResult.Yes)
                    continue;

                var setup = new BankSetupWindow(group.Blz) { Owner = this };
                if (setup.ShowDialog() != true)
                    continue;

                credStatus = AppSession.Vault.GetLocalBankLoginStatus(group.Blz);
                if (credStatus.State == KassenBlick.Core.Security.BankCredentialState.NotConfigured)
                    continue;
            }

            string activeUserId = credStatus.UserId;
            string? pin = credStatus.PlainPin;

            if (string.IsNullOrEmpty(pin))
            {
                var choice = PromptUnlockOrReconfigureBankDialog(
                    group.BankName,
                    activeUserId,
                    credStatus.RememberPinEnabled);

                if (choice.Action == BankUnlockAction.Cancel)
                    continue;

                if (choice.Action == BankUnlockAction.Reconfigure)
                {
                    var setup = new BankSetupWindow(group.Blz) { Owner = this };
                    if (setup.ShowDialog() == true)
                        ReloadAccounts();
                    continue;
                }

                pin = choice.Pin;
                AppSession.Vault.SaveLocalBankLogin(group.Blz, activeUserId, pin, choice.SaveFor7Days);
            }

            var progressWin = CreateBankSyncProgressWindow(group.Accounts.Count, group.BankName);
            progressWin.Show();

            try
            {
                TxtStatusBar.Text = $"Umsätze werden abgerufen ({group.BankName} – {group.Accounts.Count} Konto/Konten)...";
                var importer = new FinTsImportService(AppSession.Repo!);
                var summary = await importer.SyncAccountsForLoginAsync(
                    group.Accounts,
                    activeUserId,
                    pin,
                    AppSession.Config.Categories,
                    msg => Dispatcher.InvokeAsync(() => PromptInput("TAN-Freigabe", msg, "")).Task,
                    AppSession.CurrentActor);

                AppSession.Vault.TouchLocalBankLogin(group.Blz);
                totalImported += summary.ImportedCount;
                combinedDebugLog.AppendLine(summary.RawDebugLog);
                progressWin.Close();
            }
            catch (Exception ex)
            {
                progressWin.Close();

                if (ex.Message.Contains("9942") || ex.Message.Contains("9931") ||
                    ex.Message.Contains("gesperrt", StringComparison.OrdinalIgnoreCase))
                {
                    AppSession.Vault.LockOrClearBankPin(group.Blz);
                    MessageBox.Show(
                        $"Dein Online-Banking-Zugang bei '{group.BankName}' wurde wegen mehrfacher falscher PIN-Eingabe vorläufig gesperrt (Bankcode 9942).\n\n" +
                        "Bitte entsperre deinen Zugang zuerst im Browser/Banking-App und versuche es dann erneut.",
                        "Online-Banking vorläufig gesperrt (9942)",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    continue;
                }

                if (ex.Message.Contains("PIN", StringComparison.OrdinalIgnoreCase))
                    AppSession.Vault.LockOrClearBankPin(group.Blz);

                MessageBox.Show($"Bankabruf für '{group.BankName}' fehlgeschlagen:\n\n{ex.Message}", "Bankabruf-Fehler", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        await AppSession.Sync!.PushAfterSaveAsync();
        UpdateSyncStatusBar();
        ReloadAccounts();

        TxtStatusBar.Text = $"Bankabruf erfolgreich: {totalImported} neue Umsätze abgerufen.";

        if (AppSession.Config.ShowFinTsDebugLog && combinedDebugLog.Length > 0)
            ShowTempLog("FinTS Übertragungsprotokoll (Debug)", combinedDebugLog.ToString());
        else
            MessageBox.Show($"Bankabruf abgeschlossen!\n\nEs wurden insgesamt {totalImported} neue Umsätze über alle hinterlegten Bankzugänge abgerufen.",
                "Bankabruf abgeschlossen", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private enum BankUnlockAction { Cancel, Unlock, Reconfigure }

    private static (BankUnlockAction Action, string Pin, bool SaveFor7Days) PromptUnlockOrReconfigureBankDialog(
        string bankName, string userId, bool defaultRemember)
    {
        var win = new Window
        {
            Title = "Banking-Zugang entsperren",
            Width = 470,
            Height = 265,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize
        };
        var sp = new StackPanel { Margin = new Thickness(16) };
        sp.Children.Add(new TextBlock
        {
            Text = $"Zugang für {bankName} (Kennung: {userId}) ist gesperrt oder nach 7 Tagen Inaktivität abgelaufen.\nBitte Online-Banking-Passwort/PIN eingeben oder Zugang neu einrichten:",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10)
        });

        var pb = new PasswordBox { Height = 32, Padding = new Thickness(6, 4, 6, 4) };
        sp.Children.Add(pb);

        var chk = new CheckBox
        {
            Content = "Online-Banking-PIN für 7 Tage verschlüsselt merken (verlängert sich bei Nutzung)",
            IsChecked = defaultRemember,
            Margin = new Thickness(0, 10, 0, 0),
            FontSize = 12
        };
        sp.Children.Add(chk);

        var action = BankUnlockAction.Cancel;
        var btnBar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        var btnReconfig = new Button { Content = "Zugang neu einrichten", Height = 32, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(0, 0, 8, 0) };
        var btnUnlock = new Button { Content = "Mit Passwort einloggen", Height = 32, Padding = new Thickness(14, 0, 14, 0), IsDefault = true };

        btnReconfig.Click += (_, _) => { action = BankUnlockAction.Reconfigure; win.DialogResult = true; };
        btnUnlock.Click += (_, _) =>
        {
            if (string.IsNullOrEmpty(pb.Password)) return;
            action = BankUnlockAction.Unlock;
            win.DialogResult = true;
        };

        btnBar.Children.Add(btnReconfig);
        btnBar.Children.Add(btnUnlock);
        sp.Children.Add(btnBar);

        win.Content = sp;
        pb.Focus();
        return win.ShowDialog() == true ? (action, pb.Password, chk.IsChecked == true) : (BankUnlockAction.Cancel, "", false);
    }

    private Window CreateBankSyncProgressWindow(int accountCount, string bankName)
    {
        var win = new Window
        {
            Title = "Bankabruf aktiv",
            Width = 380,
            Height = 145,
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            WindowStyle = WindowStyle.ToolWindow
        };
        var sp = new StackPanel { Margin = new Thickness(18), VerticalAlignment = VerticalAlignment.Center };
        sp.Children.Add(new TextBlock
        {
            Text = $"Umsätze werden abgerufen ({accountCount} Konto/Konten – {bankName})...",
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12)
        });
        sp.Children.Add(new ProgressBar { IsIndeterminate = true, Height = 16 });
        win.Content = sp;
        return win;
    }

    private static (string Pin, bool SaveFor7Days) PromptBankPinDialog(string title, string label)
    {
        var win = new Window { Title = title, Width = 440, Height = 225, WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize };
        var sp = new StackPanel { Margin = new Thickness(16) };
        sp.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) });

        var pb = new PasswordBox { Height = 30, Padding = new Thickness(6, 4, 6, 4) };
        sp.Children.Add(pb);

        var chk = new CheckBox
        {
            Content = "Online-Banking-PIN auf eigene Verantwortung für 7 Tage verschlüsselt merken",
            Margin = new Thickness(0, 10, 0, 0),
            FontSize = 12
        };
        sp.Children.Add(chk);

        var btn = new Button { Content = "Abruf starten", Width = 110, Height = 32, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0), IsDefault = true };
        btn.Click += (_, _) => win.DialogResult = true;
        sp.Children.Add(btn);

        win.Content = sp;
        pb.Focus();
        return win.ShowDialog() == true ? (pb.Password, chk.IsChecked == true) : ("", false);
    }

    private async void BtnImportCsv_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedAccount == null) return;
        var dlg = new OpenFileDialog { Filter = "Bank-CSV|*.csv|Alle Dateien|*.*" };
        if (dlg.ShowDialog() != true) return;

        var importer = new CsvBankImporter(AppSession.Repo!);
        var mapDlg = new CsvImportMappingWindow(importer, dlg.FileName, _selectedAccount) { Owner = this };
        if (mapDlg.ShowDialog() == true)
        {
            await AppSession.Sync!.PushAfterSaveAsync();
            ReloadTransactions();
            TxtStatusBar.Text = $"CSV-Import: {mapDlg.ImportedCount} neue Buchungen, {mapDlg.DuplicateCount} Duplikate übersprungen.";
        }
    }

    private async void BtnExportAudit_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog { Filter = "ZIP-Archiv|*.zip", FileName = $"KassenBlick_Pruefungspaket_{DateTime.Today.Year}.zip" };
        if (dlg.ShowDialog() != true) return;

        await AppSession.Exporter!.ExportKassenprueferZipAsync(dlg.FileName, AppSession.Config.VereinName, DateTime.Today.Year, _selectedAccount?.Id);
        TxtStatusBar.Text = "Kassenprüfer-ZIP erfolgreich erstellt.";
        MessageBox.Show("Kassenprüfer-Paket wurde erstellt!", "Export fertig", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private static string PromptInput(string title, string label, string defaultVal)
    {
        var win = new Window { Title = title, Width = 420, Height = 190, WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize };
        var sp = new StackPanel { Margin = new Thickness(16) };
        sp.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) });
        var tb = new TextBox { Text = defaultVal, Height = 28 };
        sp.Children.Add(tb);
        var btn = new Button { Content = "OK", Width = 90, Height = 30, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0), IsDefault = true };
        btn.Click += (_, _) => win.DialogResult = true;
        sp.Children.Add(btn);
        win.Content = sp;
        return win.ShowDialog() == true ? tb.Text : "";
    }

    private static string PromptPassword(string title, string label)
    {
        var win = new Window
        {
            Title = title,
            Width = 420,
            Height = 185,
            Owner = Application.Current.MainWindow,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize
        };
        var sp = new StackPanel { Margin = new Thickness(16) };
        sp.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) });
        var pb = new PasswordBox { Height = 28 };
        sp.Children.Add(pb);
        var btn = new Button { Content = "OK", Width = 90, Height = 30, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0), IsDefault = true };
        btn.Click += (_, _) => win.DialogResult = true;
        sp.Children.Add(btn);
        win.Content = sp;
        pb.Focus();
        return win.ShowDialog() == true ? pb.Password : "";
    }


    private static void ShowTempLog(string title, string logText)
    {
        var win = new Window { Title = title, Width = 760, Height = 520, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var tb = new TextBox
        {
            Text = logText,
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            FontFamily = new System.Windows.Media.FontFamily("Consolas"),
            Margin = new Thickness(12),
            Padding = new Thickness(8)
        };
        win.Content = tb;
        win.ShowDialog();
    }
    private bool _isDarkMode;

    private async void MenuFileSync_Click(object sender, RoutedEventArgs e)
    {
        if (!AppSession.IsRemoteConfigured || AppSession.Sync == null)
        {
            TxtStatusBar.Text = "Lokaler Modus aktiv – alle Änderungen sind lokal gespeichert.";
            return;
        }

        try
        {
            TxtStatusBar.Text = "Synchronisiere mit Server...";
            await AppSession.RefreshStorageTokenIfNeededAsync();
            await AppSession.Sync.PushAfterSaveAsync();
            UpdateSyncStatusBar();
            TxtStatusBar.Text = "Speichern & Server-Abgleich erfolgreich.";
        }
        catch (Exception ex)
        {
            MessageBox.Show("Synchronisierung fehlgeschlagen:\n\n" + ex.Message, "Sync-Hinweis", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void MenuFileChangeMasterPassword_Click(object sender, RoutedEventArgs e)
    {
        string oldPw = PromptPassword("Master-Passwort ändern", "Aktuelles Master-Passwort eingeben:");
        if (string.IsNullOrEmpty(oldPw)) return;

        string newPw = PromptPassword("Neues Master-Passwort", "Neues Master-Passwort (mind. 6 Zeichen) eingeben:");
        if (newPw.Length < 6)
        {
            MessageBox.Show("Das neue Master-Passwort muss mindestens 6 Zeichen lang sein.", "Hinweis", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        string confirmPw = PromptPassword("Neues Master-Passwort bestätigen", "Neues Master-Passwort wiederholen:");
        if (newPw != confirmPw)
        {
            MessageBox.Show("Die beiden neuen Passwörter stimmen nicht überein.", "Fehler", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            AppSession.Db!.ChangeMasterPassword(oldPw, newPw);
            AppSession.Vault.UpdateCachedMasterPassword(newPw);
            AppSession.Repo!.AppendAuditEntry(AppSession.CurrentActor, "MASTER_PW_CHANGE", "Security", "MasterPassword", "Master-Passwort geändert");
            if (AppSession.IsRemoteConfigured && AppSession.Sync != null)
                _ = AppSession.Sync.PushAfterSaveAsync();

            MessageBox.Show("Master-Passwort wurde erfolgreich geändert.", "Erfolg", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show("Passwort konnte nicht geändert werden (altes Passwort falsch?):\n\n" + ex.Message, "Fehler", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void MenuFileChangeAppPin_Click(object sender, RoutedEventArgs e)
    {
        string masterPw = PromptPassword("App-PIN ändern", "Bitte zur Bestätigung dein Master-Passwort eingeben:");
        if (string.IsNullOrEmpty(masterPw)) return;

        if (!AppSession.Db!.VerifyPassword(masterPw))
        {
            MessageBox.Show("Das eingegebene Master-Passwort ist nicht korrekt.", "Fehler", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        string newPin = PromptPassword("Neue App-PIN", "Neue App-PIN (mind. 4 Zeichen) für den 7-Tage-Schnell-Login eingeben:");
        if (newPin.Length < 4)
        {
            MessageBox.Show("Die App-PIN muss mindestens 4 Zeichen lang sein.", "Hinweis", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        string confirmPin = PromptPassword("Neue App-PIN bestätigen", "Neue App-PIN wiederholen:");
        if (newPin != confirmPin)
        {
            MessageBox.Show("Die beiden PINs stimmen nicht überein.", "Fehler", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        AppSession.Vault.UpdateAppPin(masterPw, newPin);
        MessageBox.Show("App-PIN für den 7-Tage-Schnell-Login wurde gespeichert.", "Erfolg", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void MenuFilePrint_Click(object sender, RoutedEventArgs e)
    {
        var printDlg = new PrintDialog();
        if (printDlg.ShowDialog() == true)
            printDlg.PrintVisual(GridTransactions, $"Kontoauszug – {_selectedAccount?.DisplayName ?? AppSession.Config.VereinName}");
    }

    private void MenuViewToggleTheme_Click(object sender, RoutedEventArgs e)
    {
        _isDarkMode = !_isDarkMode;
        Background = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(_isDarkMode ? "#0F172A" : "#F1F5F9"));
        BorderDetails.Background = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(_isDarkMode ? "#1E293B" : "#FFFFFF"));
        MenuThemeToggle.Header = _isDarkMode ? "Hellmodus aktivieren" : "Dunkelmodus aktivieren";
    }

    private async void MenuUpdateCheck_Click(object sender, RoutedEventArgs e)
    {
        await UpdateService.CheckForUpdatesAsync(silentIfUpToDate: false);
    }

    private async void MenuHelpChangelog_Click(object sender, RoutedEventArgs e)
    {
        await UpdateService.ShowChangelogDialogAsync(this);
    }

    private void MenuHelpAbout_Click(object sender, RoutedEventArgs e)
    {
        var about = new AboutWindow { Owner = this };
        about.ShowDialog();
    }

}
