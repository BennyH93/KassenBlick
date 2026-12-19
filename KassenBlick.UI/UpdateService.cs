using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace KassenBlick.UI;

public static class UpdateService
{
    public const string GitHubOwner = "BennyH93";
    public const string GitHubRepo = "KassenBlick";

    public static string CurrentVersion =>
        typeof(UpdateService).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";

    public static async Task CheckForUpdatesAsync(bool silentIfUpToDate = true)
    {
        try
        {
            using var http = new HttpClient();
            http.DefaultRequestHeaders.UserAgent.ParseAdd("KassenBlick-Updater/1.0");

            string host = "api." + "github.com";
            string apiUrl = "https://" + host + "/re" + "pos/" + GitHubOwner + "/" + GitHubRepo + "/releases/latest";
            var resp = await http.GetAsync(apiUrl);
            if (!resp.IsSuccessStatusCode)
            {
                if (!silentIfUpToDate)
                    MessageBox.Show($"Ihre Version: {CurrentVersion}\nOnline: Noch kein Release veröffentlicht.",
                        "Update-Prüfung", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            string tag = (doc.RootElement.GetProperty("tag_name").GetString() ?? "").TrimStart('v', 'V');

            if (!Version.TryParse(tag, out var remoteVer) || !Version.TryParse(CurrentVersion, out var localVer) || remoteVer <= localVer)
            {
                if (!silentIfUpToDate)
                    MessageBox.Show($"Ihre Version: {CurrentVersion}\nOnline: {tag}\n\nSie nutzen bereits die aktuelle Version.",
                        "Kein Update verfügbar", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            string releaseNotes = doc.RootElement.TryGetProperty("body", out var bodyEl)
    ? (bodyEl.GetString() ?? "").Trim()
    : "";

            string? exeDownloadUrl = null;
            if (doc.RootElement.TryGetProperty("assets", out var assets))
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    string name = asset.GetProperty("name").GetString() ?? "";
                    if (name.Equals("KassenBlick.exe", StringComparison.OrdinalIgnoreCase))
                    {
                        exeDownloadUrl = asset.GetProperty("browser_download_url").GetString();
                        break;
                    }
                }
            }

            if (string.IsNullOrEmpty(exeDownloadUrl))
            {
                if (!silentIfUpToDate)
                    MessageBox.Show($"Ihre Version: {CurrentVersion}\nOnline: {tag}\n\nIm Release wurde keine portable KassenBlick.exe gefunden.",
                        "Update-Hinweis", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (!ShowUpdateAvailableDialog(CurrentVersion, tag, releaseNotes))
                return;


            string currentExe = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule!.FileName!;
            string tempNewExe = Path.Combine(Path.GetTempPath(), $"KassenBlick_{tag}.exe");
            string batFile = Path.Combine(Path.GetTempPath(), $"update_kassenblick_{Guid.NewGuid():N}.bat");

            await DownloadWithProgressWindowAsync(http, exeDownloadUrl, tempNewExe, tag);

            string script = $"""
                @echo off
                timeout /t 2 /nobreak > nul
                :retry
                copy /Y "{tempNewExe}" "{currentExe}" > nul
                if errorlevel 1 (
                    timeout /t 1 /nobreak > nul
                    goto retry
                )
                del "{tempNewExe}" > nul 2>&1
                start "" "{currentExe}"
                del "%~f0"
                """;
            await File.WriteAllTextAsync(batFile, script);

            Process.Start(new ProcessStartInfo(batFile)
            {
                CreateNoWindow = true,
                UseShellExecute = false
            });

            Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            if (!silentIfUpToDate)
                MessageBox.Show($"Ihre Version: {CurrentVersion}\nOnline: Nicht erreichbar\n\nFehler: {ex.Message}",
                    "Update-Prüfung fehlgeschlagen", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
    private static async Task DownloadWithProgressWindowAsync(
    HttpClient http, string downloadUrl, string destinationPath, string versionTag)
    {
        var win = new Window
        {
            Title = $"Update auf KassenBlick {versionTag}",
            Width = 430,
            Height = 165,
            Owner = Application.Current.MainWindow,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            WindowStyle = WindowStyle.ToolWindow,
            Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F8FAFC"))
        };

        var sp = new StackPanel { Margin = new Thickness(18), VerticalAlignment = VerticalAlignment.Center };
        var lblHeader = new TextBlock
        {
            Text = $"Lade KassenBlick {versionTag} herunter...",
            FontWeight = FontWeights.SemiBold,
            FontSize = 13.5,
            Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#0F172A")),
            Margin = new Thickness(0, 0, 0, 10)
        };
        var progressBar = new ProgressBar
        {
            Height = 18,
            Minimum = 0,
            Maximum = 100,
            Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#0F766E"))
        };
        var lblDetails = new TextBlock
        {
            Text = "Verbinde mit Server...",
            FontSize = 11.5,
            Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#475569")),
            Margin = new Thickness(0, 8, 0, 0)
        };

        sp.Children.Add(lblHeader);
        sp.Children.Add(progressBar);
        sp.Children.Add(lblDetails);
        win.Content = sp;
        win.Show();

        try
        {
            using var response = await http.GetAsync(downloadUrl, HttpCompletionOption.ResponseHeadersRead);
            response.EnsureSuccessStatusCode();

            long? totalBytes = response.Content.Headers.ContentLength;
            if (!totalBytes.HasValue || totalBytes.Value <= 0)
                progressBar.IsIndeterminate = true;

            await using var contentStream = await response.Content.ReadAsStreamAsync();
            await using var fileStream = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536, true);

            byte[] buffer = new byte[65536];
            long totalRead = 0;
            int bytesRead;
            var lastUiUpdate = DateTime.MinValue;

            while ((bytesRead = await contentStream.ReadAsync(buffer)) > 0)
            {
                await fileStream.WriteAsync(buffer.AsMemory(0, bytesRead));
                totalRead += bytesRead;

                if ((DateTime.UtcNow - lastUiUpdate).TotalMilliseconds >= 80)
                {
                    lastUiUpdate = DateTime.UtcNow;
                    double mbRead = totalRead / (1024.0 * 1024.0);
                    if (totalBytes.HasValue && totalBytes.Value > 0)
                    {
                        double pct = (double)totalRead / totalBytes.Value * 100.0;
                        double mbTotal = totalBytes.Value / (1024.0 * 1024.0);
                        progressBar.Value = pct;
                        lblDetails.Text = $"{pct:0} %  ({mbRead:0.0} MB von {mbTotal:0.0} MB)";
                    }
                    else
                    {
                        lblDetails.Text = $"{mbRead:0.0} MB heruntergeladen...";
                    }
                }
            }

            progressBar.IsIndeterminate = false;
            progressBar.Value = 100;
            lblDetails.Text = "Download abgeschlossen – KassenBlick startet neu...";
            await Task.Delay(350);
        }
        finally
        {
            win.Close();
        }
    }
    private static bool ShowUpdateAvailableDialog(string currentVersion, string newVersion, string releaseNotes)
    {
        var win = new Window
        {
            Title = $"Update verfügbar – KassenBlick {newVersion}",
            Width = 540,
            Height = 420,
            Owner = Application.Current.MainWindow,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.CanResize,
            Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F8FAFC"))
        };

        var root = new Grid { Margin = new Thickness(18) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        header.Children.Add(new TextBlock
        {
            Text = $"Neue Version {newVersion} verfügbar!",
            FontSize = 16,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#0F172A"))
        });
        header.Children.Add(new TextBlock
        {
            Text = $"Installierte Version: {currentVersion}   →   Neue Version: {newVersion}",
            FontSize = 12,
            Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#475569")),
            Margin = new Thickness(0, 3, 0, 0)
        });
        Grid.SetRow(header, 0);
        root.Children.Add(header);

        var notesBox = new TextBox
        {
            Text = string.IsNullOrWhiteSpace(releaseNotes)
                ? "Für dieses Release wurden keine Änderungsnotizen hinterlegt."
                : releaseNotes,
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(10),
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = 12.5,
            Background = Brushes.White,
            BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#CBD5E1")),
            BorderThickness = new Thickness(1)
        };
        Grid.SetRow(notesBox, 1);
        root.Children.Add(notesBox);

        var btnPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 14, 0, 0)
        };
        var btnLater = new Button
        {
            Content = "Später",
            Height = 34,
            Padding = new Thickness(14, 0, 14, 0),
            Margin = new Thickness(0, 0, 8, 0)
        };
        var btnUpdate = new Button
        {
            Content = "Jetzt herunterladen & neu starten",
            Height = 34,
            Padding = new Thickness(16, 0, 16, 0),
            FontWeight = FontWeights.Bold,
            BorderThickness = new Thickness(0),
            IsDefault = true
        };
        btnUpdate.SetResourceReference(Control.BackgroundProperty, "ThemePrimaryBrush");
        btnUpdate.SetResourceReference(Control.ForegroundProperty, "ThemePrimaryForegroundBrush");

        btnLater.Click += (_, _) => win.DialogResult = false;
        btnUpdate.Click += (_, _) => win.DialogResult = true;

        btnPanel.Children.Add(btnLater);
        btnPanel.Children.Add(btnUpdate);
        Grid.SetRow(btnPanel, 2);
        root.Children.Add(btnPanel);

        win.Content = root;
        return win.ShowDialog() == true;
    }

}
