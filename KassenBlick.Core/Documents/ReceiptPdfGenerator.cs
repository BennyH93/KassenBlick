using System;
using System.IO;
using KassenBlick.Core.Models;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace KassenBlick.Core.Documents;

public static class ReceiptPdfGenerator
{
    public static string GenerateReceiptPdf(
    string outputPdfPath,
    string vereinName,
    BankAccount account,
    TransactionEntry tx,
    string receiptNumber,
    string createdBy)
    {
        var builder = new PdfDocumentBuilder();
        var page = builder.AddPage(PageSize.A4);

        // Windows TrueType-Schriftarten laden (unterstuetzt ä, ö, ü, ß und €)
        string fontsDir = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        string regularPath = Path.Combine(fontsDir, "arial.ttf");
        string boldPath = Path.Combine(fontsDir, "arialbd.ttf");
        string italicPath = Path.Combine(fontsDir, "ariali.ttf");

        PdfDocumentBuilder.AddedFont fontRegular = File.Exists(regularPath)
            ? builder.AddTrueTypeFont(File.ReadAllBytes(regularPath))
            : builder.AddStandard14Font(Standard14Font.Helvetica);

        PdfDocumentBuilder.AddedFont fontBold = File.Exists(boldPath)
            ? builder.AddTrueTypeFont(File.ReadAllBytes(boldPath))
            : fontRegular;

        PdfDocumentBuilder.AddedFont fontItalic = File.Exists(italicPath)
            ? builder.AddTrueTypeFont(File.ReadAllBytes(italicPath))
            : fontRegular;

        bool isExpense = tx.Amount < 0;
        decimal absAmount = Math.Abs(tx.Amount);

        double left = 55;
        double right = 540;
        double y = 780;

        // Kopfbereich: Vereinsname & Kasse
        page.AddText(vereinName, 14, new PdfPoint(left, y), fontBold);
        y -= 18;
        page.AddText($"Kasse / Konto: {account.DisplayName}", 10, new PdfPoint(left, y), fontRegular);

        y -= 14;
        page.DrawLine(new PdfPoint(left, y), new PdfPoint(right, y), 1.2);
        y -= 32;

        // Dokumenttitel + fortlaufende Archiv-Belegnummer oben rechts
        page.AddText("BELEG", 18, new PdfPoint(left, y), fontBold);
        if (!string.IsNullOrWhiteSpace(receiptNumber))
            page.AddText($"Archiv-Nr.: {receiptNumber}", 11, new PdfPoint(right - 135, y + 3), fontBold);
        y -= 28;

        // Betragskasten
        page.DrawRectangle(new PdfPoint(left, y - 24), right - left, 34, 0.8);
        page.AddText($"Betrag:   {absAmount:N2} €  ({(isExpense ? "Ausgabe" : "Einnahme")})", 13, new PdfPoint(left + 12, y - 12), fontBold);
        page.AddText($"Datum: {tx.BookingDate:dd.MM.yyyy}", 11, new PdfPoint(right - 135, y - 12), fontRegular);
        y -= 48;

        // Detailzeilen
        y = DrawField(page, fontBold, fontRegular, left, y,
            isExpense ? "Empfänger (gezahlt an):" : "Einzahler (erhalten von):",
            string.IsNullOrWhiteSpace(tx.PartnerName) ? "–" : tx.PartnerName);

        y = DrawField(page, fontBold, fontRegular, left, y,
            "Verwendungszweck / Grund:",
            string.IsNullOrWhiteSpace(tx.Purpose) ? "–" : tx.Purpose);

        if (!string.IsNullOrWhiteSpace(tx.InvoiceNumber))
            y = DrawField(page, fontBold, fontRegular, left, y, "Beleg-Nr.:", tx.InvoiceNumber);

        if (!string.IsNullOrWhiteSpace(tx.Department))
            y = DrawField(page, fontBold, fontRegular, left, y, "Bereich / Abteilung:", tx.Department);

        if (!string.IsNullOrWhiteSpace(tx.CategoryName))
            y = DrawField(page, fontBold, fontRegular, left, y, "Kategorie / Sphäre:", $"{tx.CategoryName} ({tx.Sphere})");

        if (!string.IsNullOrWhiteSpace(tx.ApprovedBy))
            y = DrawField(page, fontBold, fontRegular, left, y, "Sachlich geprüft / Freigabe:", tx.ApprovedBy);

        if (!string.IsNullOrWhiteSpace(tx.InternalNotes))
            y = DrawField(page, fontBold, fontRegular, left, y, "Bemerkung:", tx.InternalNotes);

        y -= 24;
        page.AddText("Zahlungsart: Barzahlung / Manuelle Kassenbuchung", 10, new PdfPoint(left, y), fontItalic);

        // Unterschriftsfelder (optional fuer Barauszahlung / Gegenzeichnung)
        y -= 60;
        page.DrawLine(new PdfPoint(left, y), new PdfPoint(left + 205, y), 0.7);
        page.DrawLine(new PdfPoint(right - 205, y), new PdfPoint(right, y), 0.7);
        y -= 13;
        page.AddText("Ort, Datum / Unterschrift Kassenführer", 8.5, new PdfPoint(left, y), fontRegular);
        page.AddText(
            isExpense ? "Unterschrift Empfänger (optional)" : "Unterschrift Einzahler (optional)",
            8.5, new PdfPoint(right - 205, y), fontRegular);

        // Rechtlicher Hinweis (Kleingedrucktes) zu maschinell erstellten Belegen ohne Unterschrift:
        // Quellen:
        // - BMF-Schreiben GoBD (Rz. 61 & Rz. 77): Belegfunktion & nachvollziehbare Protokollierung statt Formzwang ("Auf die Bezeichnung als Beleg kommt es nicht an").
        // - BStBK GoBD-Praxisleitfaden (https://bstbk.de) & Steuerpraxis (https://onlinebilanz.de):
        //   Maschinell/elektronisch erzeugte Buchungsbelege sind ohne handschriftliche Unterschrift gueltig, wenn Ersteller, Zeitpunkt und
        //   ggf. sachliche Freigabe (Vier-Augen-Prinzip) unveraenderbar im System protokolliert werden (kein Vorsteuerabzug nach § 15 UStG).
        y -= 26;
        page.AddText(
            "* Maschinell erstellter Buchungsbeleg (GoBD-protokolliert mit Ersteller und Zeitstempel) – ohne handschriftliche Unterschrift gültig,",
            8, new PdfPoint(left, y), fontItalic);
        y -= 11;
        page.AddText(
            "  sofern die sachliche Freigabe im System dokumentiert ist (kein Vorsteuerabzug im Sinne des § 15 UStG).",
            8, new PdfPoint(left, y), fontItalic);

        // Fußzeile (GoBD-Nachvollziehbarkeit mit lesbarer Archiv-Belegnummer)
        page.DrawLine(new PdfPoint(left, 65), new PdfPoint(right, 65), 0.5);
        string nrSuffix = string.IsNullOrWhiteSpace(receiptNumber) ? "" : $" • Archiv-Beleg-Nr.: {receiptNumber}";
        page.AddText(
            $"Erstellt mit KassenBlick am {DateTime.Now:dd.MM.yyyy HH:mm} durch {createdBy}{nrSuffix}",
            8, new PdfPoint(left, 50), fontItalic);

        byte[] pdfBytes = builder.Build();
        File.WriteAllBytes(outputPdfPath, pdfBytes);
        return outputPdfPath;
    }
    private static double DrawField(
    PdfPageBuilder page,
    PdfDocumentBuilder.AddedFont fontBold,
    PdfDocumentBuilder.AddedFont fontRegular,
    double left,
    double y,
    string label,
    string value)
    {
        page.AddText(label, 10, new PdfPoint(left, y), fontBold);
        page.AddText(value, 10.5, new PdfPoint(left + 165, y), fontRegular);
        return y - 22;
    }
}