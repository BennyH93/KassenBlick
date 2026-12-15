using System;
using System.Text.RegularExpressions;
using KassenBlick.Core.Models;

namespace KassenBlick.Core.Banking;

public static class SmartBankNormalizer
{
    public static void PopulateFromCamtTransaction(TransactionEntry target, object camtTx)
    {
        string rawAccount = GetProp(camtTx, "AccountCode");
        string rawBankCode = GetProp(camtTx, "BankCode");
        string rawDesc = GetProp(camtTx, "Description");
        string rawText = GetProp(camtTx, "Text");
        string rawEref = GetProp(camtTx, "EndToEndId");
        string rawMref = GetProp(camtTx, "MandateId");
        string rawCustRef = GetProp(camtTx, "CustomerRef");
        string rawPropRef = GetProp(camtTx, "ProprietaryRef");
        string rawUltimate = GetProp(camtTx, "UltimatePartnerName");

        // 1. Partner-IBAN ermitteln (1. AccountCode, 2. SEPA-Tag IBAN+, 3. Regex DE..., 4. BLZ+Konto)
        string iban = NormalizeIban(rawAccount);
        if (string.IsNullOrEmpty(iban))
            iban = ExtractSepaTag(rawDesc, "IBAN");
        if (string.IsNullOrEmpty(iban))
            iban = ExtractRegexIban(rawDesc);
        if (string.IsNullOrEmpty(iban) && Regex.IsMatch(rawBankCode, @"^\d{8}$") && Regex.IsMatch(rawAccount, @"^\d{1,10}$"))
            iban = BuildGermanIban(rawBankCode, rawAccount);

        target.PartnerIban = iban;

        // 2. Partner-BIC ermitteln (1. BankCode falls BIC, 2. SEPA-Tag BIC+)
        string bic = Regex.IsMatch(rawBankCode, @"^[A-Z]{6}[A-Z0-9]{2}([A-Z0-9]{3})?$") ? rawBankCode : "";
        if (string.IsNullOrEmpty(bic))
            bic = ExtractSepaTag(rawDesc, "BIC");
        target.PartnerBic = bic;

        // 3. Buchungsart & Referenzen bankübergreifend extrahieren
        target.BookingText = !string.IsNullOrWhiteSpace(rawText) ? rawText : ExtractSepaTag(rawDesc, "BKA");
        target.EndToEndId = CleanRef(rawEref, ExtractSepaTag(rawDesc, "EREF"));
        target.MandateId = CleanRef(rawMref, ExtractSepaTag(rawDesc, "MREF"));
        target.CustomerRef = CleanRef(rawCustRef, rawPropRef);
        target.UltimatePartnerName = rawUltimate;

        if (bool.TryParse(GetProp(camtTx, "Storno"), out bool isStorno))
            target.IsStorno = isStorno;

        // 4. Verwendungszweck von technischen SEPA-Prefixes (SVWZ+, EREF+, IBAN+) befreien
        string svwz = ExtractSepaTag(rawDesc, "SVWZ");
        target.Purpose = !string.IsNullOrWhiteSpace(svwz) ? svwz : CleanTechnicalPrefixes(rawDesc);
    }

    private static string GetProp(object obj, string name) =>
        obj.GetType().GetProperty(name)?.GetValue(obj)?.ToString()?.Trim() ?? "";

    private static string NormalizeIban(string val)
    {
        string clean = (val ?? "").Replace(" ", "").ToUpperInvariant();
        return Regex.IsMatch(clean, @"^[A-Z]{2}\d{2}[A-Z0-9]{11,30}$") ? clean : "";
    }

    private static string ExtractRegexIban(string text)
    {
        var m = Regex.Match((text ?? "").Replace(" ", ""), @"DE\d{20}", RegexOptions.IgnoreCase);
        return m.Success ? m.Value.ToUpperInvariant() : "";
    }

    private static string ExtractSepaTag(string text, string tag)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var m = Regex.Match(text, $@"(?:^|\s|\+){tag}\+([^\r\n]+?)(?=\s+(?:EREF|MREF|CRED|DEBT|SVWZ|ABWA|IBAN|BIC)\+|$)", RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value.Trim() : "";
    }

    private static string CleanRef(string primary, string fallback)
    {
        string val = string.IsNullOrWhiteSpace(primary) || primary.Equals("NOTPROVIDED", StringComparison.OrdinalIgnoreCase) ? fallback : primary;
        return val.Equals("NOTPROVIDED", StringComparison.OrdinalIgnoreCase) ? "" : val;
    }

    private static string CleanTechnicalPrefixes(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        string cleaned = Regex.Replace(raw, @"\b(?:EREF|MREF|CRED|IBAN|BIC)\+[^\s]+", "", RegexOptions.IgnoreCase);
        cleaned = Regex.Replace(cleaned, @"\bSVWZ\+", "", RegexOptions.IgnoreCase);
        return Regex.Replace(cleaned, @"\s{2,}", " ").Trim();
    }

    private static string BuildGermanIban(string blz, string accountNumber)
    {
        string bban = blz.PadLeft(8, '0') + accountNumber.PadLeft(10, '0');
        string numeric = bban + "131400"; // DE = 13 14, 00
        int mod = 0;
        foreach (char c in numeric)
            mod = (mod * 10 + (c - '0')) % 97;
        int checkDigits = 98 - mod;
        return $"DE{checkDigits:00}{bban}";
    }
}
