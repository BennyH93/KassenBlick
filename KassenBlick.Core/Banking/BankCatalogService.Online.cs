using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace KassenBlick.Core.Banking;

public partial class BankCatalogService
{
    /// <summary>
    /// Lädt die aktuelle offizielle Bankleitzahlen-Datei direkt von der Deutschen Bundesbank
    /// herunter und erzeugt daraus die lokale banks.json (für Banksuche & spätere SEPA-Überweisungen).
    /// </summary>
    public async Task<int> DownloadAndBuildFromBundesbankAsync(string targetJsonPath)
    {
        string host = string.Join(".", "www", "bundesbank", "de");
        string overviewUrl = $"https://{host}/de/aufgaben/unbarer-zahlungsverkehr/serviceangebot/bankleitzahlen/download-bankleitzahlen-602592";

        using var http = new HttpClient();
        http.DefaultRequestHeaders.UserAgent.ParseAdd("KassenBlick/1.0");

        string html = await http.GetStringAsync(overviewUrl);

        // Sucht automatisch den aktuellen Download-Link zur txt-Datei (blz-aktuell-txt-data.txt)
        var match = Regex.Match(html, @"href=""([^""]*blz-aktuell-txt[^""]*\.txt)""", RegexOptions.IgnoreCase);
        if (!match.Success)
            throw new InvalidOperationException("Konnte den aktuellen Bundesbank-BLZ-Link auf der Seite nicht finden.");

        string downloadUrl = match.Groups[1].Value.StartsWith("http", StringComparison.OrdinalIgnoreCase)
            ? match.Groups[1].Value
            : $"https://{host}{match.Groups[1].Value}";

        byte[] fileBytes = await http.GetByteArrayAsync(downloadUrl);
        string tempFile = Path.Combine(Path.GetTempPath(), $"blz_{Guid.NewGuid():N}.txt");

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(targetJsonPath)!);
            await File.WriteAllBytesAsync(tempFile, fileBytes);
            return ImportBundesbankBlzFile(tempFile, targetJsonPath);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    /// <summary>
    /// Hilfsmethode für spätere SEPA-Überweisungen & GiroCode:
    /// Ermittelt zu einer beliebigen deutschen IBAN sofort Bankname & BIC aus der banks.json.
    /// </summary>
    public BankCatalogEntry? FindByIban(string iban)
    {
        string clean = (iban ?? "").Replace(" ", "").ToUpperInvariant();
        if (clean.Length < 12 || !clean.StartsWith("DE")) return null;
        string blz = clean.Substring(4, 8);
        return _entries.FirstOrDefault(e => e.Blz == blz);
    }
}
