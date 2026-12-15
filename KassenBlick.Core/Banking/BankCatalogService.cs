using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace KassenBlick.Core.Banking;

public record BankCatalogEntry(
    string Blz,
    string Bic,
    string BankName,
    string City,
    string FinTsUrl)
{
    public string DisplayLabel => string.IsNullOrWhiteSpace(City)
        ? $"{BankName} (BLZ {Blz} • {Bic})"
        : $"{BankName} – {City} (BLZ {Blz} • {Bic})";
}

public partial class BankCatalogService
{
    private readonly List<BankCatalogEntry> _entries = new();

    public IReadOnlyList<BankCatalogEntry> AllEntries => _entries;

    /// <summary>
    /// Lädt eine JSON-Bankliste (Format: [{"blz":"...","bic":"...","name":"...","city":"...","url":"..."}])
    /// und ergänzt fehlende FinTS-URLs automatisch anhand der deutschen Institutsgruppen-Logik.
    /// </summary>
    public void LoadFromJsonFile(string jsonPath)
    {
        if (!File.Exists(jsonPath)) return;

        using var doc = JsonDocument.Parse(File.ReadAllText(jsonPath));
        _entries.Clear();

        foreach (var item in doc.RootElement.EnumerateArray())
        {
            string blz = item.TryGetProperty("blz", out var b) ? b.GetString() ?? "" : "";
            string bic = item.TryGetProperty("bic", out var c) ? c.GetString() ?? "" : "";
            string name = item.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
            string city = item.TryGetProperty("city", out var o) ? o.GetString() ?? "" : "";
            string url = item.TryGetProperty("url", out var u) ? u.GetString() ?? "" : "";

            if (string.IsNullOrWhiteSpace(url))
                url = InferFinTsUrlFromBlz(blz);

            if (!string.IsNullOrWhiteSpace(blz) && !string.IsNullOrWhiteSpace(name))
                _entries.Add(new BankCatalogEntry(blz.Trim(), bic.Trim().ToUpperInvariant(), name.Trim(), city.Trim(), url.Trim()));
        }
    }

    /// <summary>
    /// Importiert die offizielle kostenlose Bundesbank-BLZ-Textdatei (blz-aktuell-txt-data.txt / .csv)
    /// und baut daraus automatisch den kompletten deutschen Bankenkatalog mit BIC & FinTS-URLs.
    /// </summary>
    public int ImportBundesbankBlzFile(string filePath, string targetJsonPath)
    {
        var lines = File.ReadAllLines(filePath, System.Text.Encoding.Latin1);
        var map = new Dictionary<string, BankCatalogEntry>();

        foreach (string line in lines)
        {
            if (line.Length < 150) continue;
            string blz = line.Substring(0, 8).Trim();
            string merkmal = line.Substring(8, 1); // '1' = bankleitzahlführendes Institut
            if (merkmal != "1") continue;

            string name = line.Substring(9, 58).Trim();
            string city = line.Substring(72, 35).Trim();
            string bic = line.Substring(139, 11).Trim().ToUpperInvariant();
            string url = InferFinTsUrlFromBlz(blz);

            map[blz] = new BankCatalogEntry(blz, bic, name, city, url);
        }

        _entries.Clear();
        _entries.AddRange(map.Values.OrderBy(e => e.BankName));

        var exportObjects = _entries.Select(e => new { blz = e.Blz, bic = e.Bic, name = e.BankName, city = e.City, url = e.FinTsUrl });
        File.WriteAllText(targetJsonPath, JsonSerializer.Serialize(exportObjects, new JsonSerializerOptions { WriteIndented = true }));
        return _entries.Count;
    }

    /// <summary>
    /// Live-Suche wie bei Sofortüberweisung: filtert nach Bankname, Stadt, BLZ oder BIC.
    /// </summary>
    public List<BankCatalogEntry> Search(string query, int maxResults = 25)
    {
        if (string.IsNullOrWhiteSpace(query))
            return _entries.Take(maxResults).ToList();

        var tokens = query.Trim().ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);

        return _entries
            .Where(e => tokens.All(t =>
                e.BankName.Contains(t, StringComparison.OrdinalIgnoreCase) ||
                e.City.Contains(t, StringComparison.OrdinalIgnoreCase) ||
                e.Blz.StartsWith(t, StringComparison.OrdinalIgnoreCase) ||
                e.Bic.StartsWith(t, StringComparison.OrdinalIgnoreCase)))
            .Take(maxResults)
            .ToList();
    }

    public static string InferFinTsUrlFromBlz(string blz)
    {
        if (blz.Length != 8) return "";
        char groupDigit = blz[3];

        if (groupDigit == '6' || groupDigit == '9')
            return string.Concat("https://", "fints2.atruvia.de", "/cgi-bin/hbciservlet");

        if (groupDigit == '5')
        {
            return blz[0] switch
            {
                '6' => string.Concat("https://", "banking-bw1.s-fints-pt-bw.de", "/fints30"),
                '7' => string.Concat("https://", "banking-by1.s-fints-pt-by.de", "/fints30"),
                '5' => string.Concat("https://", "banking-he1.s-fints-pt-he.de", "/fints30"),
                '3' or '4' => string.Concat("https://", "banking-nw1.s-fints-pt-nw.de", "/fints30"),
                _ => string.Concat("https://", "banking-ni1.s-fints-pt-ni.de", "/fints30")
            };
        }

        return "";
    }
}
