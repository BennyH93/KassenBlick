using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace KassenBlick.Core.Banking;

public record BankLookupResult(
    string Blz,
    string AccountNumber,
    string BankName,
    string Bic,
    string FinTsUrl,
    bool IsExactMatch);

public class GermanBankResolver
{
    private readonly Dictionary<string, (string Name, string Bic, string FinTsUrl)> _directory = new();

    /// <summary>
    /// Lädt optional eine erweiterte Bankentabelle (BLZ -> Name, BIC, FinTS-URL) aus JSON,
    /// damit neue Banken/Fusionen ohne App-Neuprogrammierung gepflegt werden können.
    /// </summary>
    public void LoadDirectoryFromJson(string jsonFilePath)
    {
        if (!File.Exists(jsonFilePath)) return;
        using var doc = JsonDocument.Parse(File.ReadAllText(jsonFilePath));
        foreach (var prop in doc.RootElement.EnumerateObject())
        {
            string name = prop.Value.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
            string bic = prop.Value.TryGetProperty("bic", out var b) ? b.GetString() ?? "" : "";
            string url = prop.Value.TryGetProperty("url", out var u) ? u.GetString() ?? "" : "";
            _directory[prop.Name] = (name, bic, url);
        }
    }

    public BankLookupResult ResolveFromIban(string rawIban)
    {
        string iban = (rawIban ?? "").Replace(" ", "").ToUpperInvariant();
        if (iban.Length != 22 || !iban.StartsWith("DE"))
            return new BankLookupResult("", "", "Unbekannt", "", "", false);

        string blz = iban.Substring(4, 8);
        string accountNumber = iban.Substring(12, 10).TrimStart('0');
        return ResolveFromBlz(blz, accountNumber);
    }

    public BankLookupResult ResolveFromBlz(string rawBlz, string accountNumber = "")
    {
        string blz = (rawBlz ?? "").Replace(" ", "");
        if (blz.Length != 8)
            return new BankLookupResult(blz, accountNumber, "Unbekannt", "", "", false);

        // 1. Exakter Treffer aus eingebettetem / aktualisierbarem Bundesbank-Verzeichnis
        if (_directory.TryGetValue(blz, out var exact))
            return new BankLookupResult(blz, accountNumber, exact.Name, exact.Bic, exact.FinTsUrl, true);

        // 2. Automatische Institutsgruppen-Erkennung nach offizieller Bundesbank-BLZ-Systematik
        char groupDigit = blz[3];

        // Genossenschaftsbanken (Volksbanken & Raiffeisenbanken -> Rechenzentrum Atruvia)
        if (groupDigit == '6' || groupDigit == '9')
        {
            string url = string.Concat("https://", "fints2.atruvia.de", "/cgi-bin/hbciservlet");
            return new BankLookupResult(blz, accountNumber, "Volksbank / Raiffeisenbank (Atruvia)", "", url, false);
        }

        // Sparkassen (4. Stelle = '5')
        if (groupDigit == '5')
        {
            string url = ResolveSparkasseUrlByRegion(blz[0]);
            return new BankLookupResult(blz, accountNumber, "Sparkasse", "", url, false);
        }

        return new BankLookupResult(blz, accountNumber, "Bankinstitut", "", "", false);
    }

    private static string ResolveSparkasseUrlByRegion(char regionDigit) => regionDigit switch
    {
        '6' => string.Concat("https://", "banking-bw1.s-fints-pt-bw.de", "/fints30"), // Baden-Württemberg
        '7' => string.Concat("https://", "banking-by1.s-fints-pt-by.de", "/fints30"), // Bayern
        '5' => string.Concat("https://", "banking-he1.s-fints-pt-he.de", "/fints30"), // Hessen
        '3' or '4' => string.Concat("https://", "banking-nw1.s-fints-pt-nw.de", "/fints30"), // NRW
        _ => string.Concat("https://", "banking-ni1.s-fints-pt-ni.de", "/fints30")
    };
}
