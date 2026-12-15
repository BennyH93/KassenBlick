using System.Collections.ObjectModel;
using System.Windows;
using KassenBlick.Core.Models;

namespace KassenBlick.UI;

public partial class ManageAccountsWindow : Window
{
    private readonly ObservableCollection<BankAccount> _accounts;

    public ManageAccountsWindow()
    {
        InitializeComponent();
        _accounts = new ObservableCollection<BankAccount>(AppSession.Repo!.GetAllBankAccounts());
        GridAccounts.ItemsSource = _accounts;
    }

    private void BtnMoveUp_Click(object sender, RoutedEventArgs e)
    {
        int idx = GridAccounts.SelectedIndex;
        if (idx <= 0) return;

        _accounts.Move(idx, idx - 1);
        GridAccounts.SelectedIndex = idx - 1;
    }

    private void BtnMoveDown_Click(object sender, RoutedEventArgs e)
    {
        int idx = GridAccounts.SelectedIndex;
        if (idx < 0 || idx >= _accounts.Count - 1) return;

        _accounts.Move(idx, idx + 1);
        GridAccounts.SelectedIndex = idx + 1;
    }

    private async void BtnSave_Click(object sender, RoutedEventArgs e)
    {
        for (int i = 0; i < _accounts.Count; i++)
        {
            var acc = _accounts[i];
            if (string.IsNullOrWhiteSpace(acc.DisplayName))
                acc.DisplayName = string.IsNullOrWhiteSpace(acc.Iban) ? "Barkasse" : acc.Iban;

            acc.SortOrder = i;
            AppSession.Repo!.UpsertBankAccount(acc, AppSession.CurrentActor);
        }

        await AppSession.Sync!.PushAfterSaveAsync();
        DialogResult = true;
        Close();
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
    private void AliasBox_GotFocus(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: BankAccount acc })
            GridAccounts.SelectedItem = acc;
    }

}
