using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using MimeKit;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;
using UglyToad.PdfPig.Tokens;

namespace KassenBlick.Core.Documents;

public record ExtractedDocumentInfo(
    string FullText,
    string SuggestedSenderOrApprover,
    decimal? DetectedAmount,
    DateTime? DetectedDate,
    string DetectedInvoiceNumber,
    string DetectedDocumentType,
    List<(string FileName, byte[] Content)> EmbeddedAttachments,
    string SuggestedPurpose = "",
    bool? SuggestedIsExpense = null,
    List<string>? DetectedCandidates = null);

public static class DocumentTextExtractor
{
    public static ExtractedDocumentInfo AnalyzeFile(string filePath, string ownVereinName = "", string ownOrgAliases = "")
    {
        string ext = Path.GetExtension(filePath).ToLowerInvariant();
        return ext switch
        {
            ".pdf" => ExtractFromPdf(filePath, ownVereinName, ownOrgAliases),
            ".xml" => ExtractFromEInvoiceXml(File.ReadAllBytes(filePath), File.ReadAllText(filePath), ownVereinName, ownOrgAliases)
                      ?? ParseUnstructuredInvoiceText(File.ReadAllText(filePath), ".xml", ownVereinName, ownOrgAliases),
            ".eml" => ExtractFromEml(filePath),
            ".txt" or ".csv" => ParseUnstructuredInvoiceText(File.ReadAllText(filePath), ext, ownVereinName, ownOrgAliases),
            _ => new ExtractedDocumentInfo(Path.GetFileName(filePath), "", null, null, "", "Beleg", new())
        };
    }

    private static bool IsOwnOrganization(string candidate, string ownVereinName, string ownOrgAliases)
    {
        if (string.IsNullOrWhiteSpace(candidate)) return false;

        var tokens = new List<string>();
        if (!string.IsNullOrWhiteSpace(ownVereinName))
            tokens.Add(ownVereinName.Trim());

        if (!string.IsNullOrWhiteSpace(ownOrgAliases))
        {
            tokens.AddRange(ownOrgAliases
                .Split(new[] { ',', ';', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(a => a.Trim())
                .Where(a => a.Length >= 3));
        }

        foreach (string alias in tokens)
        {
            if (candidate.Contains(alias, StringComparison.OrdinalIgnoreCase) ||
                alias.Contains(candidate, StringComparison.OrdinalIgnoreCase))
                return true;

            // Wort-Abgleich (mindestens 2 signifikante Wörter > 3 Zeichen stimmen überein)
            var words = alias.Split(new[] { ' ', '-', '.', ',', '(', ')' }, StringSplitOptions.RemoveEmptyEntries)
                .Where(w => w.Length > 3 && !w.Equals("e.V.", StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (words.Count >= 2 && words.Count(w => candidate.Contains(w, StringComparison.OrdinalIgnoreCase)) >= 2)
                return true;
        }

        return false;
    }

    private static ExtractedDocumentInfo ExtractFromPdf(string filePath, string ownVereinName, string ownOrgAliases)
    {
        var sb = new StringBuilder();
        byte[]? embeddedXmlBytes = null;

        using (var pdf = PdfDocument.Open(filePath))
        {
            foreach (var page in pdf.GetPages())
                sb.AppendLine(ContentOrderTextExtractor.GetText(page));

            embeddedXmlBytes = TryExtractEmbeddedXmlFromPdf(pdf);
        }

        string text = sb.ToString();
        if (embeddedXmlBytes != null)
        {
            var eInvoice = ExtractFromEInvoiceXml(embeddedXmlBytes, text, ownVereinName, ownOrgAliases);
            if (eInvoice != null)
                return eInvoice;
        }

        return ParseUnstructuredInvoiceText(text, ".pdf", ownVereinName, ownOrgAliases);
    }
    private static T? Resolve<T>(PdfDocument pdf, IToken? token) where T : class, IToken
    {
        if (token is T direct) return direct;
        if (token is IndirectReferenceToken refTok)
            return pdf.Structure.GetObject(refTok.Data)?.Data as T;
        return null;
    }

    private static byte[]? TryExtractEmbeddedXmlFromPdf(PdfDocument pdf)
    {
        try
        {
            var catalog = pdf.Structure?.Catalog?.CatalogDictionary;
            if (catalog == null || !catalog.TryGet(NameToken.Names, out var namesTok)) return null;

            var namesDict = Resolve<DictionaryToken>(pdf, namesTok);
            if (namesDict == null || !namesDict.TryGet(NameToken.EmbeddedFiles, out var efTok)) return null;

            return FindXmlStreamRecursive(pdf, Resolve<DictionaryToken>(pdf, efTok));
        }
        catch { return null; }
    }

    private static byte[]? FindXmlStreamRecursive(PdfDocument pdf, DictionaryToken? node)
    {
        if (node == null) return null;

        if (node.TryGet(NameToken.Names, out var namesArrTok) && Resolve<ArrayToken>(pdf, namesArrTok) is { } arr)
        {
            for (int i = 0; i + 1 < arr.Data.Count; i += 2)
            {
                string fileName = Resolve<StringToken>(pdf, arr.Data[i])?.Data ?? "";
                if (fileName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
                {
                    var fileSpec = Resolve<DictionaryToken>(pdf, arr.Data[i + 1]);
                    if (fileSpec != null && fileSpec.TryGet(NameToken.Ef, out var efSubTok))
                    {
                        var efSub = Resolve<DictionaryToken>(pdf, efSubTok);
                        if (efSub != null && efSub.TryGet(NameToken.F, out var streamTok))
                        {
                            var stream = Resolve<StreamToken>(pdf, streamTok);
                            if (stream != null)
                                return stream.Decode(pdf.Structure.FilterProvider).ToArray();
                        }
                    }
                }
            }
        }

        if (node.TryGet(NameToken.Kids, out var kidsTok) && Resolve<ArrayToken>(pdf, kidsTok) is { } kids)
        {
            foreach (var kidRef in kids.Data)
            {
                var found = FindXmlStreamRecursive(pdf, Resolve<DictionaryToken>(pdf, kidRef));
                if (found != null) return found;
            }
        }

        return null;
    }

    // Liest ZUGFeRD, Factur-X (CII) und XRechnung (UBL) komplett lizenzfrei per System.Xml.Linq!
    private static ExtractedDocumentInfo? ExtractFromEInvoiceXml(byte[] xmlBytes, string pdfVisualText, string ownVereinName, string ownOrgAliases)
    {
        try
        {
            using var ms = new MemoryStream(xmlBytes);
            var doc = XDocument.Load(ms);
            var root = doc.Root;
            if (root == null) return null;

            string FirstVal(params string[] localNames) =>
                root.Descendants()
                    .FirstOrDefault(e => localNames.Contains(e.Name.LocalName, StringComparer.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(e.Value))
                    ?.Value.Trim() ?? "";

            string PartyName(string partyLocalName) =>
                root.Descendants()
                    .FirstOrDefault(e => e.Name.LocalName.Equals(partyLocalName, StringComparison.OrdinalIgnoreCase))
                    ?.Descendants()
                    .FirstOrDefault(e => e.Name.LocalName.Equals("Name", StringComparison.OrdinalIgnoreCase))
                    ?.Value.Trim() ?? "";

            string invoiceNo = root.Descendants()
                .Where(e => e.Name.LocalName == "ID" && (e.Parent?.Name.LocalName is "ExchangedDocument" or "Invoice"))
                .Select(e => e.Value.Trim()).FirstOrDefault() ?? FirstVal("ID");

            string rawDate = FirstVal("DateTimeString", "IssueDate");
            DateTime? invDate = null;
            if (DateTime.TryParseExact(rawDate, new[] { "yyyyMMdd", "yyyy-MM-dd" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
                invDate = dt;

            string seller = PartyName("SellerTradeParty");
            if (string.IsNullOrEmpty(seller)) seller = PartyName("AccountingSupplierParty");

            string buyer = PartyName("BuyerTradeParty");
            if (string.IsNullOrEmpty(buyer)) buyer = PartyName("AccountingCustomerParty");

            bool weAreSeller = IsOwnOrganization(seller, ownVereinName, ownOrgAliases);
            bool weAreBuyer = IsOwnOrganization(buyer, ownVereinName, ownOrgAliases);

            bool isExpense = weAreSeller ? false : true;
            string partner = weAreSeller ? buyer : seller;
            if (string.IsNullOrWhiteSpace(partner)) partner = !string.IsNullOrWhiteSpace(buyer) ? buyer : seller;

            string amountStr = FirstVal("DuePayableAmount", "GrandTotalAmount", "PayableAmount", "TaxInclusiveAmount");
            decimal? amount = decimal.TryParse(amountStr, NumberStyles.Any, CultureInfo.InvariantCulture, out decimal parsedAmt) ? parsedAmt : null;

            var lineNames = root.Descendants()
                .Where(e => e.Name.LocalName == "Name" && (e.Parent?.Name.LocalName is "SpecifiedTradeProduct" or "Item"))
                .Select(e => e.Value.Trim())
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Distinct()
                .ToList();

            string note = FirstVal("Content", "Note");
            string purpose = !string.IsNullOrWhiteSpace(note) && note.Length <= 120
                ? note
                : string.Join(" | ", lineNames.Take(3));

            var candidates = CollectAllCandidatesFromText(pdfVisualText, ownVereinName, ownOrgAliases);
            if (!string.IsNullOrWhiteSpace(seller)) candidates.Insert(0, $"Verkäufer (XML): {seller}");
            if (!string.IsNullOrWhiteSpace(buyer)) candidates.Insert(1, $"Käufer (XML): {buyer}");
            foreach (var l in lineNames.Take(6)) candidates.Add($"Position: {l}");

            return new ExtractedDocumentInfo(
                FullText: pdfVisualText,
                SuggestedSenderOrApprover: partner,
                DetectedAmount: amount,
                DetectedDate: invDate,
                DetectedInvoiceNumber: invoiceNo,
                DetectedDocumentType: "Rechnung",
                EmbeddedAttachments: new(),
                SuggestedPurpose: purpose,
                SuggestedIsExpense: isExpense,
                DetectedCandidates: candidates.Distinct().ToList());
        }
        catch { return null; }
    }

    private static ExtractedDocumentInfo ParseUnstructuredInvoiceText(string text, string extension, string ownVereinName, string ownOrgAliases)
    {
        var lines = text
            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .Where(l => !string.IsNullOrWhiteSpace(l))
            .ToList();

        string invNo = DetectInvoiceNumber(text);
        DateTime? date = DetectInvoiceDate(text);
        decimal? amount = DetectInvoiceTotalAmount(lines, text);

        bool weAreSender = lines.Take(6).Any(l => IsOwnOrganization(l, ownVereinName, ownOrgAliases));

        // Partner erkennen: Eigene Organisation, reine E-Mail-Adressen, PLZ und Kopfzeilen überspringen!
        string partner = "";
        for (int i = 0; i < Math.Min(lines.Count, 16); i++)
        {
            string l = lines[i];
            if (l.Length < 4 || l.Length > 70) continue;
            if (l.Contains('@') && !l.Contains(' ')) continue; // Reine E-Mail-Zeile wie vorstand@mein-verein.de überspringen
            if (Regex.IsMatch(l, @"^(Rechnung|Quittung|Lieferschein|Seite\s*\d|Datum|Kunden|Auftrag|Bestell|IBAN|BIC|USt|Steuer|Tel|Fax|Mail|E-Mail|www\.|http|\d{5}\s)", RegexOptions.IgnoreCase)) continue;
            if (IsOwnOrganization(l, ownVereinName, ownOrgAliases)) continue;

            partner = l;
            break;
        }

        string purpose = "";
        int invLineIdx = lines.FindIndex(l => Regex.IsMatch(l, @"^(Rechnung|Betreff)\b", RegexOptions.IgnoreCase));
        if (invLineIdx >= 0 && invLineIdx + 1 < lines.Count)
        {
            string nextLine = lines[invLineIdx + 1];
            if (nextLine.Length >= 5 && nextLine.Length <= 100 && !nextLine.StartsWith("Vielen Dank", StringComparison.OrdinalIgnoreCase))
                purpose = nextLine;
        }

        var candidates = CollectAllCandidatesFromText(text, ownVereinName, ownOrgAliases);

        return new ExtractedDocumentInfo(
            FullText: text,
            SuggestedSenderOrApprover: partner,
            DetectedAmount: amount,
            DetectedDate: date,
            DetectedInvoiceNumber: invNo,
            DetectedDocumentType: DetectDocumentType(text, extension),
            EmbeddedAttachments: new(),
            SuggestedPurpose: purpose,
            SuggestedIsExpense: !weAreSender,
            DetectedCandidates: candidates);
    }

    private static List<string> CollectAllCandidatesFromText(string text, string ownVereinName, string ownOrgAliases)
    {
        var list = new List<string>();
        if (string.IsNullOrWhiteSpace(text)) return list;

        // 1. Alle erkannten Nummern (Rechnung, Kunde, Auftrag, Beleg)
        foreach (Match m in Regex.Matches(text, @"\b(Rechnungs?(?:-?Nr\.?|nummer)?|Kunden-?Nr\.?|Auftrags-?Nr\.?|Bestell-?Nr\.?|Beleg-?Nr\.?)[\s:#\-]*([A-Z0-9][A-Z0-9\-/\.]{2,24})", RegexOptions.IgnoreCase))
            list.Add($"{m.Groups[1].Value.Trim()}: {m.Groups[2].Value.Trim().TrimEnd('.', ',')}");

        // 2. Alle Daten (dd.MM.yyyy)
        var dates = Regex.Matches(text, @"\b(\d{2}\.\d{2}\.20\d{2})\b").Select(m => m.Groups[1].Value).Distinct().Take(5);
        foreach (var d in dates) list.Add($"Datum: {d}");

        // 3. Alle Euro-Beträge
        var amounts = Regex.Matches(text, @"(?<!\d)(\d{1,3}(?:\.\d{3})*,\d{2})\s*(?:€|EUR)?\b")
            .Select(m => m.Groups[1].Value)
            .Distinct()
            .Take(8);
        foreach (var a in amounts) list.Add($"Betrag: {a} €");

        // 4. E-Mail-Adressen & IBANs (eigene Organisation markieren)
        foreach (Match m in Regex.Matches(text, @"[A-Z0-9._%+\-]+@[A-Z0-9.\-]+\.[A-Z]{2,}", RegexOptions.IgnoreCase).Take(4))
        {
            string tag = IsOwnOrganization(m.Value, ownVereinName, ownOrgAliases) ? " (eigene Org)" : "";
            list.Add($"E-Mail{tag}: {m.Value}");
        }
        foreach (Match m in Regex.Matches(text, @"\bDE\d{2}(?:\s?\d{4}){4}\s?\d{2}\b").Take(3))
            list.Add($"IBAN: {m.Value}");

        return list.Distinct().ToList();
    }

    private static ExtractedDocumentInfo ExtractFromEml(string filePath)
    {
        var message = MimeMessage.Load(filePath);
        string sender = message.From.Mailboxes.FirstOrDefault() is { } mb
            ? (string.IsNullOrWhiteSpace(mb.Name) ? mb.Address : $"{mb.Name} <{mb.Address}>")
            : message.From.ToString();

        string body = message.TextBody ?? message.HtmlBody ?? "";
        string combinedText = $"Betreff: {message.Subject}\nVon: {sender}\nDatum: {message.Date:dd.MM.yyyy}\n\n{body}";

        var attachments = new List<(string FileName, byte[] Content)>();
        foreach (var attachment in message.Attachments.OfType<MimePart>())
        {
            // Typische eingebettete Signatur-Logos (inline ohne echten Anhangscharakter) überspringen
            if (attachment.IsAttachment == false &&
                attachment.ContentDisposition?.Disposition?.Equals("inline", StringComparison.OrdinalIgnoreCase) == true &&
                attachment.ContentType.MediaType.Equals("image", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            using var ms = new MemoryStream();
            attachment.Content.DecodeTo(ms);
            string name = attachment.FileName ?? $"Anhang_{attachments.Count + 1}.bin";
            if (ms.Length > 0)
                attachments.Add((name, ms.ToArray()));
        }

        return new ExtractedDocumentInfo(
            FullText: combinedText,
            SuggestedSenderOrApprover: sender,
            DetectedAmount: DetectInvoiceTotalAmount(combinedText.Split('\n').ToList(), combinedText),
            DetectedDate: message.Date.DateTime,
            DetectedInvoiceNumber: DetectInvoiceNumber(combinedText),
            DetectedDocumentType: "E-Mail",
            EmbeddedAttachments: attachments,
            SuggestedPurpose: message.Subject ?? "");
    }

    public static string DetectInvoiceNumber(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var m = Regex.Match(text,
            @"(?:Rechnungs?(?:-?Nr\.?|nummer)?|Beleg-?Nr\.?|Invoice(?:\s*No\.?)?|RE-?Nr\.?|\bRNR\b)[\s:#\-]*([0-9]{4}[\-/][0-9A-Z\-/]{1,20}|[A-Z0-9][A-Z0-9\-/\.]{2,24})",
            RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value.Trim().TrimEnd('.', ',') : "";
    }

    public static string DetectDocumentType(string text, string extension)
    {
        if (extension.Equals(".eml", StringComparison.OrdinalIgnoreCase)) return "E-Mail";
        if (string.IsNullOrWhiteSpace(text)) return "Beleg";

        if (Regex.IsMatch(text, @"Zuwendungsbestätigung|Spendenbescheinigung|Geldzuwendung", RegexOptions.IgnoreCase))
            return "Spendenbescheinigung";
        if (Regex.IsMatch(text, @"\bQuittung\b|\bKassenbon\b|\bBarverkauf\b", RegexOptions.IgnoreCase))
            return "Quittung";
        if (Regex.IsMatch(text, @"\bRechnung\b|Rechnungsnummer|Rechnungsdatum|Rechnungsbetrag|\bInvoice\b", RegexOptions.IgnoreCase))
            return "Rechnung";

        return "Beleg";
    }

    private static decimal? DetectInvoiceTotalAmount(List<string> lines, string fullText)
    {
        // 1. Gezielt in Summen-/Gesamtbetragszeilen suchen
        var totalKeywords = new[] { "gesamtbetrag", "rechnungsbetrag", "endbetrag", "zahlbetrag", "zu zahlen", "bruttobetrag", "summe brutto", "gesamtsumme" };
        foreach (string line in lines.AsEnumerable().Reverse())
        {
            if (totalKeywords.Any(k => line.Contains(k, StringComparison.OrdinalIgnoreCase)))
            {
                var m = Regex.Match(line, @"(\d{1,3}(?:\.\d{3})*,\d{2})");
                if (m.Success && decimal.TryParse(m.Groups[1].Value, NumberStyles.Any, CultureInfo.GetCultureInfo("de-DE"), out decimal val) && val > 0)
                    return val;
            }
        }

        // 2. Fallback: Nur echte Euro-Beträge mit Komma (z. B. 1.234,56 €) – keine Punkte als Dezimalzeichen (verhindert PLZ/Datum/IDs!)
        var euroMatches = Regex.Matches(fullText, @"(?<!\d)(\d{1,3}(?:\.\d{3})*,\d{2})\s*(?:€|EUR)\b");
        decimal? max = null;
        foreach (Match m in euroMatches)
        {
            if (decimal.TryParse(m.Groups[1].Value, NumberStyles.Any, CultureInfo.GetCultureInfo("de-DE"), out decimal val) && val > 0)
            {
                if (max == null || val > max.Value) max = val;
            }
        }
        return max;
    }

    private static DateTime? DetectInvoiceDate(string text)
    {
        var labeled = Regex.Match(text, @"(?:Rechnungsdatum|Belegdatum|Datum)[\s:]*(\d{2}\.\d{2}\.20\d{2})", RegexOptions.IgnoreCase);
        if (labeled.Success && DateTime.TryParseExact(labeled.Groups[1].Value, "dd.MM.yyyy", CultureInfo.GetCultureInfo("de-DE"), DateTimeStyles.None, out DateTime dt1))
            return dt1;

        var any = Regex.Match(text, @"\b(\d{2}\.\d{2}\.20\d{2})\b");
        if (any.Success && DateTime.TryParseExact(any.Groups[1].Value, "dd.MM.yyyy", CultureInfo.GetCultureInfo("de-DE"), DateTimeStyles.None, out DateTime dt2))
            return dt2;

        return null;
    }
}
