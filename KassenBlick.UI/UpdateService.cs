using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;

namespace KassenBlick.UI;

public static class UpdateService
{
    public const string GitHubOwner = "BennyH93";
    public const string GitHubRepo = "KassenBlick";

    public static string CurrentVersion =>
        typeof(UpdateService).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";

    public static async Task CheckForUpdatesAsync(bool silentIfUpToDate = true)
    {
        try
        {
            using var http = new HttpClient();
            http.DefaultRequestHeaders.UserAgent.ParseAdd("KassenBlick-Updater/1.0");

            string host = "api." + "github.com";
            string apiUrl = "https://" + host + "/re" + "pos/" + GitHubOwner + "/" + GitHubRepo + "/releases/latest";
            var resp = await http.GetAsync(apiUrl);
            if (!resp.IsSuccessStatusCode)
            {
                if (!silentIfUpToDate)
                    MessageBox.Show($"Ihre Version: {CurrentVersion}\nOnline: Noch kein Release veröffentlicht.",
                        "Update-Prüfung", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            string tag = (doc.RootElement.GetProperty("tag_name").GetString() ?? "").TrimStart('v', 'V');

            if (!Version.TryParse(tag, out var remoteVer) || !Version.TryParse(CurrentVersion, out var localVer) || remoteVer <= localVer)
            {
                if (!silentIfUpToDate)
                    MessageBox.Show($"Ihre Version: {CurrentVersion}\nOnline: {tag}\n\nSie nutzen bereits die aktuelle Version.",
                        "Kein Update verfügbar", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            // Download-URL der portablen KassenBlick.exe aus dem Release suchen
            string? exeDownloadUrl = null;
            if (doc.RootElement.TryGetProperty("assets", out var assets))
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    string name = asset.GetProperty("name").GetString() ?? "";
                    if (name.Equals("KassenBlick.exe", StringComparison.OrdinalIgnoreCase))
                    {
                        exeDownloadUrl = asset.GetProperty("browser_download_url").GetString();
                        break;
                    }
                }
            }

            if (string.IsNullOrEmpty(exeDownloadUrl))
            {
                if (!silentIfUpToDate)
                    MessageBox.Show($"Ihre Version: {CurrentVersion}\nOnline: {tag}\n\nIm Release wurde keine portable KassenBlick.exe gefunden.",
                        "Update-Hinweis", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var answer = MessageBox.Show(
                $"Ihre Version: {CurrentVersion}\nOnline: {tag}\n\nEs ist ein Update verfügbar. Möchten Sie die neue KassenBlick.exe jetzt herunterladen und neu starten?",
                "Update verfügbar",
                MessageBoxButton.YesNo,
                MessageBoxImage.Information);

            if (answer != MessageBoxResult.Yes) return;

            string currentExe = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule!.FileName!;
            string tempNewExe = Path.Combine(Path.GetTempPath(), $"KassenBlick_{tag}.exe");
            string batFile = Path.Combine(Path.GetTempPath(), $"update_kassenblick_{Guid.NewGuid():N}.bat");

            byte[] exeBytes = await http.GetByteArrayAsync(exeDownloadUrl);
            await File.WriteAllBytesAsync(tempNewExe, exeBytes);

            // Kleines Hilfsskript wartet bis KassenBlick beendet ist, tauscht die EXE aus und startet sie neu
            string script = $"""
                @echo off
                timeout /t 2 /nobreak > nul
                :retry
                copy /Y "{tempNewExe}" "{currentExe}" > nul
                if errorlevel 1 (
                    timeout /t 1 /nobreak > nul
                    goto retry
                )
                del "{tempNewExe}" > nul 2>&1
                start "" "{currentExe}"
                del "%~f0"
                """;
            await File.WriteAllTextAsync(batFile, script);

            Process.Start(new ProcessStartInfo(batFile)
            {
                CreateNoWindow = true,
                UseShellExecute = false
            });

            Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            if (!silentIfUpToDate)
                MessageBox.Show($"Ihre Version: {CurrentVersion}\nOnline: Nicht erreichbar\n\nFehler: {ex.Message}",
                    "Update-Prüfung fehlgeschlagen", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
