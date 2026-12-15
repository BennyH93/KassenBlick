using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using KassenBlick.Core.Storage;

namespace KassenBlick.UI;

public partial class CloudFolderBrowserDialog : Window
{
    private sealed class BrowserEntry
    {
        public string Name { get; init; } = "";
        public bool IsDatabaseFile { get; init; }
        public string Icon => IsDatabaseFile ? "🗄️" : "📁";
        public FontWeight Weight => IsDatabaseFile ? FontWeights.SemiBold : FontWeights.Normal;
    }

    private readonly IStorageProvider _storage;
    private readonly bool _allowDatabaseSelection;

    public string SelectedRelativePath { get; private set; }
    public string? SelectedDatabaseRelativePath { get; private set; }

    public CloudFolderBrowserDialog(IStorageProvider storage, string initialRelativePath = "", bool allowDatabaseSelection = false)
    {
        InitializeComponent();
        _storage = storage;
        _allowDatabaseSelection = allowDatabaseSelection;
        SelectedRelativePath = initialRelativePath.Replace('\\', '/').Trim('/');
        Loaded += async (_, _) => await LoadEntriesAsync();
    }

    private async Task LoadEntriesAsync()
    {
        try
        {
            TxtInfo.Text = "Lade Inhalt...";
            TxtCurrentPath.Text = string.IsNullOrEmpty(SelectedRelativePath) ? "/ (Hauptverzeichnis)" : $"/{SelectedRelativePath}";
            BtnUp.IsEnabled = !string.IsNullOrEmpty(SelectedRelativePath);
            BtnSelect.Content = "Ordner übernehmen";

            var entries = new List<BrowserEntry>();

            var folders = await _storage.ListFoldersAsync(SelectedRelativePath);
            entries.AddRange(folders.Select(f => new BrowserEntry { Name = f, IsDatabaseFile = false }));

            if (_allowDatabaseSelection)
            {
                var files = await _storage.ListFilesAsync(SelectedRelativePath);
                entries.AddRange(files
                    .Select(f => System.IO.Path.GetFileName(f.Replace('\\', '/')))
                    .Where(name => name.EndsWith(".db", StringComparison.OrdinalIgnoreCase))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Select(name => new BrowserEntry { Name = name, IsDatabaseFile = true }));
            }

            ListFolders.ItemsSource = entries;
            TxtInfo.Text = entries.Count == 0
                ? "Keine weiteren Unterordner."
                : (_allowDatabaseSelection ? "Ordner öffnen oder .db-Datei direkt auswählen." : "Doppelklick öffnet einen Unterordner.");
        }
        catch (Exception ex)
        {
            TxtInfo.Text = "Fehler: " + ex.Message;
        }
    }

    private void ListFolders_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ListFolders.SelectedItem is BrowserEntry entry && entry.IsDatabaseFile)
            BtnSelect.Content = "Datenbank auswählen";
        else
            BtnSelect.Content = "Ordner übernehmen";
    }

    private async void ListFolders_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ListFolders.SelectedItem is not BrowserEntry entry) return;

        string fullRelPath = string.IsNullOrEmpty(SelectedRelativePath)
            ? entry.Name
            : $"{SelectedRelativePath}/{entry.Name}";

        if (entry.IsDatabaseFile)
        {
            SelectedDatabaseRelativePath = fullRelPath;
            DialogResult = true;
            Close();
            return;
        }

        SelectedRelativePath = fullRelPath;
        await LoadEntriesAsync();
    }

    private async void BtnUp_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(SelectedRelativePath)) return;
        int idx = SelectedRelativePath.LastIndexOf('/');
        SelectedRelativePath = idx > 0 ? SelectedRelativePath[..idx] : "";
        await LoadEntriesAsync();
    }

    private async void BtnCreateFolder_Click(object sender, RoutedEventArgs e)
    {
        string name = TxtNewFolderName.Text.Trim().Trim('/');
        if (string.IsNullOrWhiteSpace(name)) return;

        try
        {
            TxtInfo.Text = $"Erstelle '{name}'...";
            string newPath = string.IsNullOrEmpty(SelectedRelativePath) ? name : $"{SelectedRelativePath}/{name}";
            await _storage.CreateFolderAsync(newPath);
            TxtNewFolderName.Text = "";
            SelectedRelativePath = newPath;
            await LoadEntriesAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show("Ordner konnte nicht angelegt werden: " + ex.Message, "Hinweis");
        }
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e) => Close();

    private void BtnSelect_Click(object sender, RoutedEventArgs e)
    {
        if (ListFolders.SelectedItem is BrowserEntry highlighted)
        {
            string fullRelPath = string.IsNullOrEmpty(SelectedRelativePath)
                ? highlighted.Name
                : $"{SelectedRelativePath}/{highlighted.Name}";

            if (highlighted.IsDatabaseFile)
            {
                SelectedDatabaseRelativePath = fullRelPath;
                DialogResult = true;
                Close();
                return;
            }

            SelectedRelativePath = fullRelPath;
        }

        SelectedDatabaseRelativePath = null;
        DialogResult = true;
        Close();
    }
}
