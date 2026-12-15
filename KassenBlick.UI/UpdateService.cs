using System;
using System.Threading.Tasks;
using System.Windows;
using Velopack;
using Velopack.Sources;

namespace KassenBlick.UI;

public static class UpdateService
{
    public const string GitHubRepoUrl = "https://github.com";

    public static string CurrentVersion =>
        typeof(UpdateService).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";

    public static async Task CheckForUpdatesAsync(bool silentIfUpToDate = true)
    {
        if (GitHubRepoUrl.Contains("DEIN-USER", StringComparison.OrdinalIgnoreCase))
        {
            if (!silentIfUpToDate)
                MessageBox.Show(
                    $"Ihre Version: {CurrentVersion}\nOnline: (GitHub-URL noch nicht hinterlegt)\n\nBitte tragen Sie in UpdateService.cs Ihre GitHub-Repository-URL ein.",
                    "Update-Prüfung", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try
        {
            var mgr = new UpdateManager(new GithubSource(GitHubRepoUrl, accessToken: null, prerelease: false));
            var newVersion = await mgr.CheckForUpdatesAsync();

            if (newVersion == null)
            {
                if (!silentIfUpToDate)
                    MessageBox.Show(
                        $"Ihre Version: {CurrentVersion}\nOnline: {CurrentVersion}\n\nSie nutzen bereits die aktuelle Version.",
                        "Kein Update verfügbar", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            string remoteVer = newVersion.TargetFullRelease.Version.ToString();

            if (!mgr.IsInstalled)
            {
                if (!silentIfUpToDate)
                    MessageBox.Show(
                        $"Ihre Version: {CurrentVersion}\nOnline: {remoteVer}\n\nEin Update ist verfügbar (im Entwicklungsmodus bitte über Setup installieren).",
                        "Update verfügbar", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var answer = MessageBox.Show(
                $"Ihre Version: {CurrentVersion}\nOnline: {remoteVer}\n\nEs ist ein Update verfügbar. Möchten Sie es jetzt herunterladen und die App neu starten?",
                "Update verfügbar",
                MessageBoxButton.YesNo,
                MessageBoxImage.Information);

            if (answer == MessageBoxResult.Yes)
            {
                await mgr.DownloadUpdatesAsync(newVersion);
                mgr.ApplyUpdatesAndRestart(newVersion);
            }
        }
        catch (Exception ex)
        {
            if (!silentIfUpToDate)
                MessageBox.Show($"Ihre Version: {CurrentVersion}\nOnline: Nicht erreichbar\n\nFehler: {ex.Message}",
                    "Update-Prüfung fehlgeschlagen", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
