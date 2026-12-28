using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace KassenBlick.UI;

public partial class UpdateDialog : Window
{
    private readonly bool _isUpdateMode;

    public bool CheckForUpdatesRequested { get; private set; }

    public UpdateDialog(string currentVersion, string? newVersion, string markdownNotes, bool isUpdateMode)
    {
        InitializeComponent();
        _isUpdateMode = isUpdateMode;

        if (_isUpdateMode)
        {
            Title = $"Update verfügbar – KassenBlick {newVersion}";
            TxtTitle.Text = $"Neue Version {newVersion} verfügbar!";
            TxtSubtitle.Text = "Möchtest du das Update jetzt herunterladen und installieren?";
            TxtVersionBadge.Text = $"{currentVersion}  →  {newVersion}";
            TxtSectionHeader.Text = $"Was ist neu in Version {newVersion}";
            TxtFooterHint.Text = "KassenBlick wird nach dem Download automatisch neu gestartet.";
            BtnSecondary.Content = "Später";
            BtnPrimary.Content = "Jetzt herunterladen & neu starten";
        }
        else
        {
            Title = "Änderungsprotokoll – KassenBlick";
            TxtTitle.Text = "Änderungsprotokoll";
            TxtSubtitle.Text = "Übersicht über neue Funktionen und Verbesserungen";
            TxtVersionBadge.Text = $"Installiert: {currentVersion}";
            TxtSectionHeader.Text = "Versionshistorie";
            TxtFooterHint.Text = "Änderungen werden zentral im Release-Log gepflegt.";
            BtnSecondary.Content = "Nach Updates suchen";
            BtnPrimary.Content = "Schließen";
        }

        string text = string.IsNullOrWhiteSpace(markdownNotes)
            ? "Für dieses Release wurden keine Änderungsnotizen hinterlegt."
            : markdownNotes;

        DocViewer.Document = BuildFlowDocument(text);
    }

    private void BtnPrimary_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
    }

    private void BtnSecondary_Click(object sender, RoutedEventArgs e)
    {
        if (!_isUpdateMode)
            CheckForUpdatesRequested = true;
        DialogResult = false;
    }

    private static FlowDocument BuildFlowDocument(string markdown)
    {
        var doc = new FlowDocument
        {
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = 13,
            Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#1E293B")),
            PagePadding = new Thickness(14, 10, 14, 14)
        };

        var lines = markdown.Replace("\r\n", "\n").Split('\n');
        List? currentList = null;

        void FlushList()
        {
            if (currentList != null)
            {
                doc.Blocks.Add(currentList);
                currentList = null;
            }
        }

        foreach (string rawLine in lines)
        {
            string line = rawLine.TrimEnd();

            if (string.IsNullOrWhiteSpace(line))
            {
                FlushList();
                continue;
            }

            // Hauptüberschrift (# ...) im Changelog-Modus überspringen, da sie schon im Header steht
            if (line.StartsWith("# ", StringComparison.Ordinal))
            {
                FlushList();
                continue;
            }

            // Versions-Überschrift (## [1.0.10060] - 2026-12-28)
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                FlushList();
                string heading = line[3..].Trim();
                var p = new Paragraph
                {
                    Margin = new Thickness(0, doc.Blocks.Count == 0 ? 2 : 14, 0, 6),
                    Padding = new Thickness(0, 0, 0, 4),
                    BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#E2E8F0")),
                    BorderThickness = new Thickness(0, 0, 0, 1),
                    FontSize = 14.5,
                    FontWeight = FontWeights.Bold,
                    Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#0F172A"))
                };
                p.Inlines.Add(new Run(heading));
                doc.Blocks.Add(p);
                continue;
            }

            // Kategorie-Überschrift (### Hinzugefügt / ### Geändert)
            if (line.StartsWith("### ", StringComparison.Ordinal))
            {
                FlushList();
                string sub = line[4..].Trim();
                var p = new Paragraph
                {
                    Margin = new Thickness(0, 8, 0, 4),
                    FontSize = 13,
                    FontWeight = FontWeights.Bold,
                    Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#0F766E"))
                };
                p.Inlines.Add(new Run(sub));
                doc.Blocks.Add(p);
                continue;
            }

            // Aufzählungspunkt (- ... oder * ...)
            string trimmed = line.TrimStart();
            if (trimmed.StartsWith("- ", StringComparison.Ordinal) || trimmed.StartsWith("* ", StringComparison.Ordinal))
            {
                currentList ??= new List
                {
                    MarkerStyle = TextMarkerStyle.Disc,
                    Margin = new Thickness(0, 2, 0, 6),
                    Padding = new Thickness(18, 0, 0, 0)
                };

                var itemPara = new Paragraph
                {
                    Margin = new Thickness(0, 2, 0, 3),
                    LineHeight = 20
                };
                AddFormattedInlines(itemPara.Inlines, trimmed[2..].Trim());
                currentList.ListItems.Add(new ListItem(itemPara));
                continue;
            }

            // Normaler Absatz
            FlushList();
            var para = new Paragraph
            {
                Margin = new Thickness(0, 2, 0, 6),
                LineHeight = 20
            };
            AddFormattedInlines(para.Inlines, trimmed);
            doc.Blocks.Add(para);
        }

        FlushList();
        return doc;
    }

    private static void AddFormattedInlines(InlineCollection inlines, string text)
    {
        // Erkennt **fett** und `code`
        var tokenRegex = new Regex(@"(\*\*[^*]+\*\*|`[^`]+`)");
        int lastIndex = 0;

        foreach (Match match in tokenRegex.Matches(text))
        {
            if (match.Index > lastIndex)
                inlines.Add(new Run(text[lastIndex..match.Index]));

            string token = match.Value;
            if (token.StartsWith("**", StringComparison.Ordinal) && token.EndsWith("**", StringComparison.Ordinal))
            {
                inlines.Add(new Run(token[2..^2])
                {
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#0F172A"))
                });
            }
            else if (token.StartsWith("`", StringComparison.Ordinal) && token.EndsWith("`", StringComparison.Ordinal))
            {
                inlines.Add(new Run(token[1..^1])
                {
                    FontFamily = new FontFamily("Consolas"),
                    FontSize = 12,
                    Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F1F5F9")),
                    Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#334155"))
                });
            }

            lastIndex = match.Index + match.Length;
        }

        if (lastIndex < text.Length)
            inlines.Add(new Run(text[lastIndex..]));
    }
}
