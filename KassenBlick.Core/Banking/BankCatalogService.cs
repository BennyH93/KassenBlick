using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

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

    public BankCatalogService()
    {
        LoadBuiltInBanks();
    }

    public void LoadBuiltInBanks()
    {
        _entries.Clear();
        _entries.AddRange(new[]
        {
            new BankCatalogEntry("12030000", "BYLADEM1001", "DKB Deutsche Kreditbank", "Berlin", "https://dkb.de"),
            new BankCatalogEntry("50010517", "INGDDEFFXXX", "ING-DiBa", "Frankfurt am Main", "https://ing.de"),
            new BankCatalogEntry("43060967", "GENODEM1GLS", "GLS Gemeinschaftsbank", "Bochum", "https://atruvia.de"),
            new BankCatalogEntry("37020500", "BFSWDE33XXX", "Bank für Sozialwirtschaft (SozialBank)", "Köln", "https://sozialbank.de"),
            new BankCatalogEntry("62090100", "GENODES1VHB", "Volksbank Heilbronn", "Heilbronn", "https://atruvia.de"),
            new BankCatalogEntry("62050000", "HEISDE66XXX", "Kreissparkasse Heilbronn", "Heilbronn", "https://s-fints-pt-bw.de"),
            new BankCatalogEntry("60050101", "SOLADEST600", "BW-Bank (Landesbank Baden-Württemberg)", "Stuttgart", "https://s-fints-pt-bw.de"),
            new BankCatalogEntry("50040000", "COBADEFFXXX", "Commerzbank", "Frankfurt am Main", "https://commerzbank.de"),
            new BankCatalogEntry("10070000", "DEUTDEBBXXX", "Deutsche Bank", "Berlin", "https://db.com"),
            new BankCatalogEntry("10010010", "PBNKDEFFXXX", "Postbank", "Berlin", "https://postbank.de"),
            new BankCatalogEntry("50031000", "TRODDEF1XXX", "Triodos Bank Deutschland", "Frankfurt am Main", "https://atruvia.de"),
            new BankCatalogEntry("83094495", "GENODEF1ETK", "EthikBank", "Eisenberg", "https://atruvia.de"),
            new BankCatalogEntry("52060410", "GENODEF1EK1", "Evangelische Bank", "Kassel", "https://atruvia.de"),
            new BankCatalogEntry("37060193", "GENODED1PAX", "Pax-Bank", "Köln", "https://atruvia.de")
        });
    }

    public void LoadFromJsonFile(string jsonPath)
    {
        if (_entries.Count == 0)
            LoadBuiltInBanks();

        if (!File.Exists(jsonPath)) return;

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(jsonPath));
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                string blz = item.TryGetProperty("blz", out var b) ? b.GetString() ?? "" : "";
                string bic = item.TryGetProperty("bic", out var c) ? c.GetString() ?? "" : "";
                string name = item.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                string city = item.TryGetProperty("city", out var o) ? o.GetString() ?? "" : "";
                string url = InferFinTsUrlFromBlz(blz);
                if (string.IsNullOrWhiteSpace(url) && item.TryGetProperty("url", out var u))
                    url = u.GetString() ?? "";

                if (!string.IsNullOrWhiteSpace(blz) && !string.IsNullOrWhiteSpace(name) && !_entries.Any(e => e.Blz == blz.Trim()))
                    _entries.Add(new BankCatalogEntry(blz.Trim(), bic.Trim().ToUpperInvariant(), name.Trim(), city.Trim(), url.Trim()));
            }
        }
        catch { }
    }

    public List<BankCatalogEntry> Search(string query, int maxResults = 25)
    {
        if (string.IsNullOrWhiteSpace(query))
            return _entries.Take(maxResults).ToList();

        string trimmed = query.Trim();
        var tokens = trimmed.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);

        var matches = _entries
            .Where(e => tokens.All(t =>
                e.BankName.Contains(t, StringComparison.OrdinalIgnoreCase) ||
                e.City.Contains(t, StringComparison.OrdinalIgnoreCase) ||
                e.Blz.StartsWith(t, StringComparison.OrdinalIgnoreCase) ||
                e.Bic.StartsWith(t, StringComparison.OrdinalIgnoreCase)))
            .Take(maxResults)
            .ToList();

        // Falls eine 8-stellige BLZ (z. B. regionale Volksbank oder Sparkasse) eingegeben wurde, die noch nicht in der Liste steht:
        if (matches.Count == 0 && Regex.IsMatch(trimmed, @"^\d{8}$"))
        {
            string inferredUrl = InferFinTsUrlFromBlz(trimmed);
            if (!string.IsNullOrWhiteSpace(inferredUrl))
            {
                string groupLabel = trimmed[3] switch
                {
                    '6' or '9' => "Volksbank / Raiffeisenbank",
                    '5' => "Sparkasse",
                    _ => "Bank"
                };
                matches.Add(new BankCatalogEntry(trimmed, "", $"{groupLabel} (BLZ {trimmed})", "", inferredUrl));
            }
        }

        return matches;
    }

    public static string InferFinTsUrlFromBlz(string blz)
    {
        blz = (blz ?? "").Trim();
        if (blz.Length != 8) return "";

        if (blz == "12030000") return "https://dkb.de";
        if (blz == "50010517") return "https://ing.de";
        if (blz == "37020500") return "https://sozialbank.de";
        if (blz == "50040000") return "https://commerzbank.de";
        if (blz == "10070000") return "https://db.com";
        if (blz == "10010010") return "https://postbank.de";

        char groupDigit = blz[3];
        if (groupDigit == '6' || groupDigit == '9')
            return "https://atruvia.de";

        if (groupDigit == '5')
        {
            return blz[0] switch
            {
                '6' => "https://s-fints-pt-bw.de",
                '7' => "https://s-fints-pt-by.de",
                '5' => "https://s-fints-pt-he.de",
                '3' or '4' => "https://s-fints-pt-nw.de",
                _ => "https://s-fints-pt-ni.de"
            };
        }

        return "";
    }
    public BankCatalogEntry? FindByIban(string iban)
    {
        string clean = (iban ?? "").Replace(" ", "").ToUpperInvariant();
        if (clean.Length < 12 || !clean.StartsWith("DE")) return null;
        string blz = clean.Substring(4, 8);
        return _entries.FirstOrDefault(e => e.Blz == blz);
    }
}
