using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using KassenBlick.Core.Models;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace KassenBlick.Core.Export;

public static class AuditPdfBuilder
{
    public static byte[] BuildAccountAuditPdf(
        string vereinName,
        BankAccount account,
        int year,
        decimal startBalance,
        decimal endBalance,
        List<TransactionEntry> accountYearTx,
        Dictionary<string, string> belegNrByTxId)
    {
        var de = CultureInfo.GetCultureInfo("de-DE");
        var builder = new PdfDocumentBuilder();

        string fontsDir = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        string regularPath = Path.Combine(fontsDir, "arial.ttf");
        string boldPath = Path.Combine(fontsDir, "arialbd.ttf");

        PdfDocumentBuilder.AddedFont fontRegular = File.Exists(regularPath)
            ? builder.AddTrueTypeFont(File.ReadAllBytes(regularPath))
            : builder.AddStandard14Font(Standard14Font.Helvetica);

        PdfDocumentBuilder.AddedFont fontBold = File.Exists(boldPath)
            ? builder.AddTrueTypeFont(File.ReadAllBytes(boldPath))
            : fontRegular;

        // Laufende Positionsnummer (1..N) pro Konto & Jahr zuweisen
        var numberedTx = accountYearTx
            .Select((tx, idx) => new { Nr = idx + 1, Tx = tx })
            .ToList();

        const double left = 40;
        const double right = 555;
        PdfPageBuilder page = null!;
        double y = 0;
        int pageNumber = 0;

        void NewPage(string sectionTitle)
        {
            page = builder.AddPage(PageSize.A4);
            pageNumber++;
            y = 800;

            page.AddText($"{vereinName} – Kassenprüfungs-Nachweis {year}", 12.5, new PdfPoint(left, y), fontBold);
            page.AddText($"Seite {pageNumber}", 9, new PdfPoint(right - 42, y + 2), fontRegular);
            y -= 16;

            page.AddText($"Konto: {Trunc(account.DisplayName, 78)}", 9.5, new PdfPoint(left, y), fontRegular);
            y -= 14;

            page.AddText(sectionTitle, 10.5, new PdfPoint(left, y), fontBold);
            y -= 8;
            page.DrawLine(new PdfPoint(left, y), new PdfPoint(right, y), 1.0);
            y -= 16;
        }

        void EnsureSpace(double needed, string sectionTitle)
        {
            if (y - needed < 45) NewPage(sectionTitle + " (Fortsetzung)");
        }

        void RenderDirectionalSection(string sectionTitle, IEnumerable<dynamic> items)
        {
            var list = items.ToList();
            NewPage($"{sectionTitle} ({list.Count} Buchungen)");

            page.AddText("Nr.", 8.5, new PdfPoint(left, y), fontBold);
            page.AddText("Datum", 8.5, new PdfPoint(left + 30, y), fontBold);
            page.AddText("Beleg", 8.5, new PdfPoint(left + 84, y), fontBold);
            page.AddText("Empfänger / Verwendungszweck", 8.5, new PdfPoint(left + 126, y), fontBold);
            AddRightAligned(page, "Betrag", 8.5, right - 44, y, fontBold);
            page.AddText("Beleg OK", 8.5, new PdfPoint(right - 38, y), fontBold);
            y -= 5;
            page.DrawLine(new PdfPoint(left, y), new PdfPoint(right, y), 0.7);
            y -= 13;

            decimal sum = 0m;
            foreach (var item in list)
            {
                TransactionEntry tx = item.Tx;
                int nr = item.Nr;

                // Belegnummern und Verwendungszweck vorab in Zeilen umbrechen, damit die Gesamthöhe der Buchung feststeht
                string bNr = belegNrByTxId.TryGetValue(tx.Id, out string? b) && !string.IsNullOrWhiteSpace(b) ? b : "–";
                var belegLines = WrapText(bNr, 7);
                var purposeLines = WrapText(tx.Purpose, 62);
                int extraLines = Math.Max(purposeLines.Count, Math.Max(0, belegLines.Count - 1));
                double rowHeight = 14 + extraLines * 10.5;
                EnsureSpace(rowHeight + 6, sectionTitle);

                sum += tx.Amount;
                string partner = Trunc(string.IsNullOrWhiteSpace(tx.PartnerName) ? "(Ohne Empfänger)" : tx.PartnerName, 48);
                string amountStr = $"{tx.Amount.ToString("N2", de)} €";

                // Kopfzeile der Buchung: Positionsnummer, Datum, erste Belegnummer, Empfänger und rechtsbündiger Betrag
                double topY = y;
                page.AddText($"#{nr:D3}", 8.5, new PdfPoint(left, topY), fontRegular);
                page.AddText(tx.BookingDate.ToString("dd.MM.yyyy"), 8.5, new PdfPoint(left + 30, topY), fontRegular);
                if (belegLines.Count > 0) page.AddText(belegLines[0], 8.5, new PdfPoint(left + 84, topY), fontRegular);
                page.AddText(partner, 8.5, new PdfPoint(left + 126, topY), fontBold);
                AddRightAligned(page, amountStr, 8.5, right - 44, topY, fontBold);

                // Zusätzliche Belegnummern untereinander ausgeben (falls mehrere Belege an der Buchung hängen)
                for (int i = 1; i < belegLines.Count; i++)
                    page.AddText(belegLines[i], 8.0, new PdfPoint(left + 84, topY - i * 10.5), fontRegular);

                // Verwendungszweck mehrzeilig unter dem Empfänger ausgeben
                for (int i = 0; i < purposeLines.Count; i++)
                    page.AddText(purposeLines[i], 8.0, new PdfPoint(left + 126, topY - (i + 1) * 10.5), fontRegular);

                // Checkbox vertikal mittig zwischen oberster und unterster Textzeile der Buchung platzieren
                double bottomY = topY - extraLines * 10.5;
                double midY = (topY + bottomY) / 2.0 - 2.0;
                page.DrawRectangle(new PdfPoint(right - 22, midY), 10, 10, 0.6);

                // Dezente graue Trennlinie unter jeder Buchungszeile ziehen
                y = bottomY - 6;
                page.SetStrokeColor(215, 222, 230);
                page.DrawLine(new PdfPoint(left, y), new PdfPoint(right, y), 0.35);
                page.SetStrokeColor(0, 0, 0);
                y -= 11;
            }

            EnsureSpace(28, sectionTitle);
            page.DrawLine(new PdfPoint(left + 260, y + 4), new PdfPoint(right, y + 4), 0.8);
            page.AddText($"Gesamtsumme {sectionTitle}:", 9.5, new PdfPoint(left + 215, y - 8), fontBold);
            AddRightAligned(page, $"{sum.ToString("N2", de)} €", 9.5, right - 44, y - 8, fontBold);
        }

        RenderDirectionalSection("1. Einnahmen", numberedTx.Where(x => x.Tx.Amount >= 0));
        RenderDirectionalSection("2. Ausgaben", numberedTx.Where(x => x.Tx.Amount < 0));

        // --- ABSCHNITT 3: FORTLAUFENDE CHRONOLOGISCHE LISTE ---
        NewPage("3. Fortlaufende chronologische Kontoliste");
        page.AddText($"Anfangsbestand 01.01.{year}: {startBalance.ToString("N2", de)} €", 9.5, new PdfPoint(left, y), fontBold);
        y -= 18;

        page.AddText("Nr.", 8.5, new PdfPoint(left, y), fontBold);
        page.AddText("Datum", 8.5, new PdfPoint(left + 30, y), fontBold);
        page.AddText("Beleg", 8.5, new PdfPoint(left + 84, y), fontBold);
        page.AddText("Empfänger / Verwendungszweck", 8.5, new PdfPoint(left + 126, y), fontBold);
        AddRightAligned(page, "Betrag", 8.5, right - 96, y, fontBold);
        AddRightAligned(page, "Saldo", 8.5, right - 26, y, fontBold);
        page.AddText("OK", 8.5, new PdfPoint(right - 18, y), fontBold);
        y -= 5;
        page.DrawLine(new PdfPoint(left, y), new PdfPoint(right, y), 0.7);
        y -= 13;

        decimal running = startBalance;
        foreach (var item in numberedTx)
        {
            TransactionEntry tx = item.Tx;
            int nr = item.Nr;

            // Belegnummern und Verwendungszweck vorab in Zeilen umbrechen, damit die Gesamthöhe der Buchung feststeht
            string bNr = belegNrByTxId.TryGetValue(tx.Id, out string? b) && !string.IsNullOrWhiteSpace(b) ? b : "–";
            var belegLines = WrapText(bNr, 7);
            var purposeLines = WrapText(tx.Purpose, 52);
            int extraLines = Math.Max(purposeLines.Count, Math.Max(0, belegLines.Count - 1));
            double rowHeight = 14 + extraLines * 10.5;
            EnsureSpace(rowHeight + 6, "3. Fortlaufende chronologische Kontoliste");

            running += tx.Amount;
            string partner = Trunc(string.IsNullOrWhiteSpace(tx.PartnerName) ? "(Ohne Empfänger)" : tx.PartnerName, 40);

            // Kopfzeile der Buchung: Positionsnummer, Datum, erste Belegnummer, Empfänger sowie rechtsbündiger Betrag und laufender Saldo
            double topY = y;
            page.AddText($"#{nr:D3}", 8.5, new PdfPoint(left, topY), fontRegular);
            page.AddText(tx.BookingDate.ToString("dd.MM.yyyy"), 8.5, new PdfPoint(left + 30, topY), fontRegular);
            if (belegLines.Count > 0) page.AddText(belegLines[0], 8.5, new PdfPoint(left + 84, topY), fontRegular);
            page.AddText(partner, 8.5, new PdfPoint(left + 126, topY), fontBold);
            AddRightAligned(page, $"{tx.Amount.ToString("N2", de)} €", 8.5, right - 96, topY, fontRegular);
            AddRightAligned(page, $"{running.ToString("N2", de)} €", 8.5, right - 26, topY, fontBold);

            // Zusätzliche Belegnummern untereinander ausgeben (falls mehrere Belege an der Buchung hängen)
            for (int i = 1; i < belegLines.Count; i++)
                page.AddText(belegLines[i], 8.0, new PdfPoint(left + 84, topY - i * 10.5), fontRegular);

            // Verwendungszweck mehrzeilig unter dem Empfänger ausgeben
            for (int i = 0; i < purposeLines.Count; i++)
                page.AddText(purposeLines[i], 8.0, new PdfPoint(left + 126, topY - (i + 1) * 10.5), fontRegular);

            // Checkbox vertikal mittig zwischen oberster und unterster Textzeile der Buchung platzieren
            double bottomY = topY - extraLines * 10.5;
            double midY = (topY + bottomY) / 2.0 - 2.0;
            page.DrawRectangle(new PdfPoint(right - 17, midY), 10, 10, 0.6);

            // Dezente graue Trennlinie unter jeder Buchungszeile ziehen
            y = bottomY - 6;
            page.SetStrokeColor(215, 222, 230);
            page.DrawLine(new PdfPoint(left, y), new PdfPoint(right, y), 0.35);
            page.SetStrokeColor(0, 0, 0);
            y -= 11;
        }

        EnsureSpace(32, "3. Fortlaufende chronologische Kontoliste");
        page.DrawLine(new PdfPoint(left, y + 4), new PdfPoint(right, y + 4), 0.8);
        page.AddText($"Endbestand 31.12.{year}: {endBalance.ToString("N2", de)} €    |    Geprüft am / Unterschrift: ___________________________", 9.5, new PdfPoint(left, y - 8), fontBold);

        return builder.Build();

    }

    private static void AddRightAligned(PdfPageBuilder page, string text, double fontSize, double rightX, double y, PdfDocumentBuilder.AddedFont font)
    {
        var letters = page.MeasureText(text, fontSize, new PdfPoint(0, 0), font);
        double width = letters.Count > 0 ? letters[^1].GlyphRectangle.Right - letters[0].GlyphRectangle.Left : text.Length * fontSize * 0.5;
        page.AddText(text, fontSize, new PdfPoint(rightX - width, y), font);
    }

    private static List<string> WrapText(string? text, int maxCharsPerLine)
    {
        var lines = new List<string>();
        if (string.IsNullOrWhiteSpace(text)) return lines;
        string clean = text.Replace("\r", " ").Replace("\n", " ").Trim();
        while (clean.Length > maxCharsPerLine)
        {
            int split = clean.LastIndexOf(' ', maxCharsPerLine);
            if (split <= maxCharsPerLine / 3) split = maxCharsPerLine;
            lines.Add(clean[..split].Trim());
            clean = clean[split..].Trim();
        }
        if (clean.Length > 0) lines.Add(clean);
        return lines;
    }

    private static string Trunc(string s, int max)
    {
        if (string.IsNullOrEmpty(s)) return "";
        string clean = s.Replace("\r", " ").Replace("\n", " ").Trim();
        return clean.Length <= max ? clean : clean[..(max - 1)] + "…";
    }

}
