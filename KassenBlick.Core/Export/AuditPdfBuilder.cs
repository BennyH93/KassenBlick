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

        // --- ABSCHNITT 1: EINNAHMEN (EIGENE SEITE) ---
        void RenderDirectionalSection(string sectionTitle, IEnumerable<dynamic> items)
        {
            var list = items.ToList();
            NewPage($"{sectionTitle} ({list.Count} Buchungen)");

            page.AddText("Nr.", 8.5, new PdfPoint(left, y), fontBold);
            page.AddText("Datum", 8.5, new PdfPoint(left + 32, y), fontBold);
            page.AddText("Beleg", 8.5, new PdfPoint(left + 88, y), fontBold);
            page.AddText("Empfänger / Verwendungszweck", 8.5, new PdfPoint(left + 132, y), fontBold);
            page.AddText("Betrag", 8.5, new PdfPoint(left + 418, y), fontBold);
            page.AddText("Beleg OK", 8.5, new PdfPoint(left + 474, y), fontBold);
            y -= 5;
            page.DrawLine(new PdfPoint(left, y), new PdfPoint(right, y), 0.7);
            y -= 13;

            decimal sum = 0m;
            int rowIdx = 0;
            foreach (var item in list)
            {
                TransactionEntry tx = item.Tx;
                int nr = item.Nr;
                bool hasPurpose = !string.IsNullOrWhiteSpace(tx.Purpose);
                double rowHeight = hasPurpose ? 25 : 15;
                EnsureSpace(rowHeight + 6, sectionTitle);

                sum += tx.Amount;
                string bNr = belegNrByTxId.TryGetValue(tx.Id, out string? b) && !string.IsNullOrWhiteSpace(b) ? b : "–";
                string partner = Trunc(string.IsNullOrWhiteSpace(tx.PartnerName) ? "(Ohne Empfänger)" : tx.PartnerName, 44);
                string amountStr = $"{tx.Amount.ToString("N2", de)} €";

                // Zeile 1: Nr, Datum, Beleg, Empfänger (fett), Betrag, 1 Prüf-Kästchen
                page.AddText($"#{nr:D3}", 8.5, new PdfPoint(left, y), fontRegular);
                page.AddText(tx.BookingDate.ToString("dd.MM.yyyy"), 8.5, new PdfPoint(left + 32, y), fontRegular);
                page.AddText(Trunc(bNr, 7), 8.5, new PdfPoint(left + 88, y), fontRegular);
                page.AddText(partner, 8.5, new PdfPoint(left + 132, y), fontBold);
                page.AddText(amountStr.PadLeft(12), 8.5, new PdfPoint(left + 382, y), fontBold);
                page.DrawRectangle(new PdfPoint(left + 488, y - 2), 10, 10, 0.6);

                // Zeile 2: Verwendungszweck sauber eingerückt darunter
                if (hasPurpose)
                {
                    y -= 11;
                    page.AddText(Trunc(tx.Purpose, 56), 8.0, new PdfPoint(left + 132, y), fontRegular);
                }

                y -= 6;
                if (++rowIdx % 5 == 0)
                    page.DrawLine(new PdfPoint(left, y + 2), new PdfPoint(right, y + 2), 0.25);
                y -= 8;
            }

            EnsureSpace(28, sectionTitle);
            page.DrawLine(new PdfPoint(left + 260, y + 4), new PdfPoint(right, y + 4), 0.8);
            string sumStr = $"{sum.ToString("N2", de)} €";
            page.AddText($"Gesamtsumme {sectionTitle}:", 9.5, new PdfPoint(left + 215, y - 8), fontBold);
            page.AddText(sumStr.PadLeft(12), 9.5, new PdfPoint(left + 382, y - 8), fontBold);
        }

        RenderDirectionalSection("1. Einnahmen", numberedTx.Where(x => x.Tx.Amount >= 0));
        RenderDirectionalSection("2. Ausgaben", numberedTx.Where(x => x.Tx.Amount < 0));

        // --- ABSCHNITT 3: FORTLAUFENDE CHRONOLOGISCHE LISTE (EIGENE SEITE) ---
        NewPage("3. Fortlaufende chronologische Kontoliste");
        page.AddText($"Anfangsbestand 01.01.{year}: {startBalance.ToString("N2", de)} €", 9.5, new PdfPoint(left, y), fontBold);
        y -= 18;

        page.AddText("Nr.", 8.5, new PdfPoint(left, y), fontBold);
        page.AddText("Datum", 8.5, new PdfPoint(left + 32, y), fontBold);
        page.AddText("Beleg", 8.5, new PdfPoint(left + 86, y), fontBold);
        page.AddText("Empfänger / Verwendungszweck", 8.5, new PdfPoint(left + 128, y), fontBold);
        page.AddText("Betrag", 8.5, new PdfPoint(left + 358, y), fontBold);
        page.AddText("Saldo", 8.5, new PdfPoint(left + 426, y), fontBold);
        page.AddText("OK", 8.5, new PdfPoint(left + 494, y), fontBold);
        y -= 5;
        page.DrawLine(new PdfPoint(left, y), new PdfPoint(right, y), 0.7);
        y -= 13;

        decimal running = startBalance;
        int chronIdx = 0;
        foreach (var item in numberedTx)
        {
            TransactionEntry tx = item.Tx;
            int nr = item.Nr;
            bool hasPurpose = !string.IsNullOrWhiteSpace(tx.Purpose);
            double rowHeight = hasPurpose ? 25 : 15;
            EnsureSpace(rowHeight + 6, "3. Fortlaufende chronologische Kontoliste");

            running += tx.Amount;
            string bNr = belegNrByTxId.TryGetValue(tx.Id, out string? b) && !string.IsNullOrWhiteSpace(b) ? b : "–";
            string partner = Trunc(string.IsNullOrWhiteSpace(tx.PartnerName) ? "(Ohne Empfänger)" : tx.PartnerName, 36);
            string amtStr = $"{tx.Amount.ToString("N2", de)} €";
            string runStr = $"{running.ToString("N2", de)} €";

            page.AddText($"#{nr:D3}", 8.5, new PdfPoint(left, y), fontRegular);
            page.AddText(tx.BookingDate.ToString("dd.MM.yyyy"), 8.5, new PdfPoint(left + 32, y), fontRegular);
            page.AddText(Trunc(bNr, 7), 8.5, new PdfPoint(left + 86, y), fontRegular);
            page.AddText(partner, 8.5, new PdfPoint(left + 128, y), fontBold);
            page.AddText(amtStr.PadLeft(11), 8.5, new PdfPoint(left + 332, y), fontRegular);
            page.AddText(runStr.PadLeft(12), 8.5, new PdfPoint(left + 398, y), fontBold);
            page.DrawRectangle(new PdfPoint(left + 495, y - 2), 10, 10, 0.6);

            if (hasPurpose)
            {
                y -= 11;
                page.AddText(Trunc(tx.Purpose, 48), 8.0, new PdfPoint(left + 128, y), fontRegular);
            }

            y -= 6;
            if (++chronIdx % 5 == 0)
                page.DrawLine(new PdfPoint(left, y + 2), new PdfPoint(right, y + 2), 0.25);
            y -= 8;
        }

        EnsureSpace(32, "3. Fortlaufende chronologische Kontoliste");
        page.DrawLine(new PdfPoint(left, y + 4), new PdfPoint(right, y + 4), 0.8);
        page.AddText($"Endbestand 31.12.{year}: {endBalance.ToString("N2", de)} €    |    Geprüft am / Unterschrift: ___________________________", 9.5, new PdfPoint(left, y - 8), fontBold);

        return builder.Build();
    }

    private static string Trunc(string s, int max)
    {
        if (string.IsNullOrEmpty(s)) return "";
        string clean = s.Replace("\r", " ").Replace("\n", " ").Trim();
        return clean.Length <= max ? clean : clean[..(max - 1)] + "…";
    }
}
