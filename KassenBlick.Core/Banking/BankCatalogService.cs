using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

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

public class BankCatalogService
{
    private readonly List<BankCatalogEntry> _entries = new();

    public IReadOnlyList<BankCatalogEntry> AllEntries => _entries;

    public async Task EnsureLoadedAndUpToDateAsync(string cacheJsonPath)
    {
        bool hasBrokenUrls = _entries.Any(e =>
            e.FinTsUrl.Equals("https://atruvia.de", StringComparison.OrdinalIgnoreCase) ||
            e.FinTsUrl.Equals("https://dkb.de", StringComparison.OrdinalIgnoreCase));

        bool needsRefresh = _entries.Count == 0
            || hasBrokenUrls
            || !File.Exists(cacheJsonPath)
            || (DateTime.UtcNow - File.GetLastWriteTimeUtc(cacheJsonPath)).TotalDays > 14;

        if (needsRefresh)
            await RefreshFromOnlineSourcesAsync(cacheJsonPath);
    }

    public async Task<int> RefreshFromOnlineSourcesAsync(string targetJsonPath)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("KassenBlick/1.0");

        // 1. Alle bekannten Community-Datenbanken als Basisebene durchsuchen
        var communityMap = await FetchAllKnownCommunityDatabasesAsync(http);

        // 2. Offizielles deutsches Bankverzeichnis der Bundesbank laden
        string bbHost = string.Join(".", "www", "bundesbank", "de");
        string overviewUrl = $"https://{bbHost}/de/aufgaben/unbarer-zahlungsverkehr/serviceangebot/bankleitzahlen/download-bankleitzahlen-602592";
        string html = await http.GetStringAsync(overviewUrl);

        var match = Regex.Match(html, @"href=""([^""]*blz-aktuell-txt[^""]*\.txt)""", RegexOptions.IgnoreCase);
        if (!match.Success)
            throw new InvalidOperationException("Bundesbank-Bankverzeichnis aktuell nicht erreichbar.");

        string downloadUrl = match.Groups[1].Value.StartsWith("http", StringComparison.OrdinalIgnoreCase)
            ? match.Groups[1].Value
            : $"https://{bbHost}{match.Groups[1].Value}";

        byte[] fileBytes = await http.GetByteArrayAsync(downloadUrl);
        string[] lines = Encoding.Latin1.GetString(fileBytes).Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);

        var map = new Dictionary<string, BankCatalogEntry>();
        foreach (string line in lines)
        {
            if (line.Length < 150 || line[8] != '1') continue;
            string blz = line.Substring(0, 8).Trim();
            string name = line.Substring(9, 58).Trim();
            string city = line.Substring(72, 35).Trim();
            string bic = line.Substring(139, 11).Trim().ToUpperInvariant();

            string url = ResolveStandardRechenzentrumUrl(blz);
            if (string.IsNullOrWhiteSpace(url) && communityMap.TryGetValue(blz, out string? cUrl))
                url = cUrl;

            map[blz] = new BankCatalogEntry(blz, bic, name, city, url);
        }

        if (map.Count == 0) return 0;

        _entries.Clear();
        _entries.AddRange(map.Values.OrderBy(e => e.BankName));

        Directory.CreateDirectory(Path.GetDirectoryName(targetJsonPath)!);
        var export = _entries.Select(e => new { blz = e.Blz, bic = e.Bic, name = e.BankName, city = e.City, url = e.FinTsUrl });
        await File.WriteAllTextAsync(targetJsonPath, JsonSerializer.Serialize(export));
        return _entries.Count;
    }

    private static string ResolveStandardRechenzentrumUrl(string blz)
    {
        if (blz.Length != 8) return "";
        char groupDigit = blz[3];

        if (groupDigit == '6' || groupDigit == '9')
            return "https://" + "fints2." + "atruvia.de" + "/cgi-bin/" + "hbciservlet";

        if (groupDigit == '5')
        {
            return blz[0] switch
            {
                '6' => "https://" + "banking-bw1." + "s-fints-pt-bw.de" + "/fints30",
                '7' => "https://" + "banking-by1." + "s-fints-pt-by.de" + "/fints30",
                '5' => "https://" + "banking-he1." + "s-fints-pt-he.de" + "/fints30",
                '3' or '4' => "https://" + "banking-nw1." + "s-fints-pt-nw.de" + "/fints30",
                _ => "https://" + "banking-ni1." + "s-fints-pt-ni.de" + "/fints30"
            };
        }

        return "";
    }
    public List<BankCatalogEntry> Search(string query, int maxResults = 30)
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

    public BankCatalogEntry? FindByIban(string iban)
    {
        string clean = (iban ?? "").Replace(" ", "").ToUpperInvariant();
        if (clean.Length < 12 || !clean.StartsWith("DE")) return null;
        string blz = clean.Substring(4, 8);
        return _entries.FirstOrDefault(e => e.Blz == blz);
    }

    public async Task SaveCustomFinTsUrlAsync(string blz, string workingUrl, string cacheJsonPath)
    {
        blz = (blz ?? "").Trim();
        workingUrl = (workingUrl ?? "").Trim();
        if (string.IsNullOrWhiteSpace(blz) || string.IsNullOrWhiteSpace(workingUrl)) return;

        int idx = _entries.FindIndex(e => e.Blz == blz);
        if (idx >= 0)
            _entries[idx] = _entries[idx] with { FinTsUrl = workingUrl };

        if (_entries.Count > 0)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(cacheJsonPath)!);
            var export = _entries.Select(e => new { blz = e.Blz, bic = e.Bic, name = e.BankName, city = e.City, url = e.FinTsUrl });
            await File.WriteAllTextAsync(cacheJsonPath, JsonSerializer.Serialize(export));
        }
    }

    public async Task<string?> DiscoverLiveFinTsUrlAsync(BankCatalogEntry bank, string? failedUrl = null)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) KassenBlick/1.0");
        http.DefaultRequestHeaders.AcceptLanguage.ParseAdd("de-DE,de;q=0.9");

        var candidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1. Typische Direktbank-Subdomains aus dem Banknamen ableiten (z. B. "DKB" -> dkb.de, "ING" -> ing.de)
        foreach (string domain in GuessBankDomains(bank.BankName))
        {
            candidates.Add($"https://fints.{domain}/fints");
            candidates.Add($"https://fints.{domain}/fints/");
            candidates.Add($"https://fints.{domain}/fints30");
            candidates.Add($"https://hbci.{domain}/fints");
        }

        // 2. Zusätzlich Web-Suche als Ergänzung
        string shortName = bank.BankName.Split(' ', '-')[0];
        string[] queries =
        {
            $"{bank.BankName} FinTS URL",
            $"{shortName} BLZ {bank.Blz} FinTS URL"
        };

        foreach (string q in queries.Distinct())
        {
            if (string.IsNullOrWhiteSpace(q)) continue;
            try
            {
                string ddgHost = "html." + "duckduckgo.com";
                string searchUrl = $"https://{ddgHost}/html/?q=" + Uri.EscapeDataString(q);
                string html = await http.GetStringAsync(searchUrl);
                string decoded = Uri.UnescapeDataString(html);

                foreach (Match m in Regex.Matches(decoded, @"https://[a-zA-Z0-9\.\-]+(?:/[a-zA-Z0-9\.\-_/~]*)?", RegexOptions.IgnoreCase))
                {
                    string url = m.Value.TrimEnd('.', ',', ';', ')', '"', '\'', '/');
                    if (IsLikelyFinTsEndpoint(url))
                        candidates.Add(url);
                }
            }
            catch { }
        }

        if (!string.IsNullOrWhiteSpace(failedUrl))
            candidates.Remove(failedUrl.Trim().TrimEnd('/'));

        foreach (string candidate in candidates.OrderByDescending(ScoreFinTsCandidate))
        {
            if (await IsEndpointReachableAsync(http, candidate))
                return candidate;
        }

        return null;
    }

    private static IEnumerable<string> GuessBankDomains(string bankName)
    {
        var domains = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string clean = (bankName ?? "").ToLowerInvariant();

        // Erstes markantes Wort als .de-Domain (z. B. "DKB" -> "dkb.de", "ING-DiBa" -> "ing.de", "Commerzbank" -> "commerzbank.de")
        var words = Regex.Matches(clean, @"[a-z0-9]{2,}")
            .Select(m => m.Value)
            .Where(w => w is not ("bank" or "ag" or "eg" or "gmbh" or "deutsche" or "volksbank" or "raiffeisenbank" or "sparkasse" or "kreissparkasse" or "stadtsparkasse" or "niederlassung" or "deutschland"))
            .ToList();

        if (words.Count > 0)
            domains.Add(words[0] + ".de");

        // Zusammengesetzter Name ohne Leerzeichen (z. B. "Commerzbank" -> "commerzbank.de", "SozialBank" -> "sozialbank.de")
        string compact = Regex.Replace(clean, @"[^a-z0-9]", "");
        if (compact.Length >= 4 && compact.Length <= 20)
            domains.Add(compact + ".de");

        return domains;
    }

    private static bool IsLikelyFinTsEndpoint(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        string host = uri.Host.ToLowerInvariant();
        if (host.Contains("duckduckgo") || host.Contains("google") || host.Contains("bing") ||
            host.Contains("wikipedia") || host.Contains("github") || host.Contains("reddit") ||
            host.Contains("gutefrage") || host.Contains("chip.de") || host.Contains("heise.de"))
            return false;

        string full = url.ToLowerInvariant();
        return full.Contains("fints") || full.Contains("hbci") || full.Contains("pintan") || full.Contains("atruvia");
    }

    private static int ScoreFinTsCandidate(string url)
    {
        string u = url.ToLowerInvariant();
        int score = 0;
        if (u.StartsWith("https://fints.")) score += 60;
        if (u.Contains("/fints")) score += 40;
        if (u.Contains("hbciservlet") || u.Contains("hbci")) score += 20;
        if (u.Contains("s-hbci.de")) score -= 30;
        return score;
    }

    private static async Task<bool> IsEndpointReachableAsync(HttpClient http, string url)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent("HNHBK:1:3+000000000000+300+0+1'", Encoding.ASCII, "text/plain")
            };
            using var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(5));
            using var resp = await http.SendAsync(req, cts.Token);
            int code = (int)resp.StatusCode;
            return code != 404 && code < 500;
        }
        catch { return false; }
    }

    private static async Task<Dictionary<string, string>> FetchAllKnownCommunityDatabasesAsync(HttpClient http)
    {
        var result = new Dictionary<string, string>();
        string rawHost = string.Join(".", "raw", "githubusercontent", "com");

        string[] knownSources =
        {
            $"https://{rawHost}/jhermsmeier/fints-institute-db/master/fints_institute.csv",
            $"https://{rawHost}/raphaelm/python-fints/master/fints/data/fints_institute.csv",
            $"https://{rawHost}/dr-duplo/python-fints-url/master/fints_institute.csv",
            $"https://{rawHost}/pecuniabanking/pecunia-client/master/fints_institute/fints_institute.csv"
        };

        foreach (string sourceUrl in knownSources)
        {
            try
            {
                string content = await http.GetStringAsync(sourceUrl);
                foreach (string line in content.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var blzMatch = Regex.Match(line, @"(?<!\d)(\d{8})(?!\d)");
                    var urlMatch = Regex.Match(line, @"(https://[^\s;,""'<>]+)", RegexOptions.IgnoreCase);
                    if (!blzMatch.Success || !urlMatch.Success) continue;

                    string blz = blzMatch.Groups[1].Value;
                    string url = urlMatch.Groups[1].Value.Trim();

                    if (url.Contains("fiducia.de", StringComparison.OrdinalIgnoreCase) ||
                        url.Contains("gad.de", StringComparison.OrdinalIgnoreCase) ||
                        url.Contains("s-hbci.de", StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (!result.ContainsKey(blz))
                        result[blz] = url;
                }
            }
            catch { }
        }

        return result;
    }
}
