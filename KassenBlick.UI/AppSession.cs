using System;
using System.IO;
using System.Net.NetworkInformation;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using KassenBlick.Core.Banking;
using KassenBlick.Core.Database;
using KassenBlick.Core.Documents;
using KassenBlick.Core.Export;
using KassenBlick.Core.Models;
using KassenBlick.Core.Security;
using KassenBlick.Core.Storage;

namespace KassenBlick.UI;

public static class AppSession
{
    private static readonly string AppDataFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "KassenBlick");

    private static readonly string ConfigFilePath = Path.Combine(AppDataFolder, "config.json");

    public static AppConfig Config { get; private set; } = LoadConfig();
    public static VaultService Vault { get; } = new(AppDataFolder);
    public static Ms365AuthService Ms365Auth { get; } = new(AppDataFolder);
    public static GermanBankResolver BankResolver { get; } = new();
    public static BankCatalogService BankCatalog { get; } = new();

    public static IStorageProvider? Storage { get; private set; }
    public static SyncEngine? Sync { get; private set; }
    public static KasseDbContext? Db { get; private set; }
    public static KasseRepository? Repo { get; private set; }
    public static ReceiptStorageService? ReceiptStorage { get; private set; }
    public static ReceiptMatcherService? Matcher { get; private set; }
    public static AuditExportService? Exporter { get; private set; }

    public static bool IsRemoteConfigured => Config.StorageMode == StorageMode.SharePointGraph;
    public static bool WasOffline { get; set; }
    public static bool RequireFolderSetupOnStartup { get; set; }

    public static string CurrentActor
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(Config.UserDisplayName) &&
                !string.Equals(Config.UserDisplayName, Environment.UserName, StringComparison.OrdinalIgnoreCase))
                return Config.UserDisplayName;

            if (!string.IsNullOrWhiteSpace(Config.ActorDisplayName))
                return Config.ActorDisplayName;

            if (!string.IsNullOrWhiteSpace(Config.Ms365UserEmail))
                return Config.Ms365UserEmail;

            if (!string.IsNullOrWhiteSpace(Config.KassiererName))
                return Config.KassiererName;

            return string.IsNullOrWhiteSpace(Config.UserDisplayName) ? Environment.UserName : Config.UserDisplayName;
        }
    }

    public static AppConfig LoadConfig()
    {
        Directory.CreateDirectory(AppDataFolder);
        if (!File.Exists(ConfigFilePath))
        {
            var defaultCfg = new AppConfig
            {
                LocalBasePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "KassenBlick-Daten")
            };
            SaveConfig(defaultCfg);
            return defaultCfg;
        }

        string json = File.ReadAllText(ConfigFilePath);
        Config = JsonSerializer.Deserialize<AppConfig>(json) ?? new AppConfig();
        return Config;
    }

    public static void SaveConfig(AppConfig config)
    {
        Directory.CreateDirectory(AppDataFolder);
        Config = config;
        string json = JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(ConfigFilePath, json);
    }

    public static async Task InitializeWorkspaceAsync(string masterPassword, string? sharePointToken = null)
    {
        string workDir = Path.Combine(AppDataFolder, "WorkCache");

        if (Config.StorageMode == StorageMode.SharePointGraph)
        {
            if (string.IsNullOrWhiteSpace(sharePointToken) && NetworkInterface.GetIsNetworkAvailable())
            {
                try
                {
                    sharePointToken = await Ms365Auth.AcquireTokenSilentOrInteractiveAsync(
                        Config.Ms365ClientId, Config.Ms365TenantId, Config.Ms365UserEmail);
                }
                catch { /* Offline-Fallback auf lokalen WorkCache mit Hinweis */ }
            }

            // Niemals still in LocalBasePath wechseln! Immer SharePointGraphStorage verwenden (auch wenn offline).
            Storage = new SharePointGraphStorage(sharePointToken ?? "", Config.SharePointSubFolder, Config.SharePointDriveId);
            if (!string.IsNullOrWhiteSpace(sharePointToken) && string.IsNullOrWhiteSpace(Config.ActorDisplayName))
            {
                try
                {
                    string displayName = await Ms365Auth.GetUserDisplayNameAsync(sharePointToken);
                    if (!string.IsNullOrWhiteSpace(displayName))
                    {
                        Config.ActorDisplayName = displayName;
                        SaveConfig(Config);
                    }
                }
                catch { }
            }

        }
        else
        {
            Storage = new LocalFolderStorage(Config.LocalBasePath);
        }

        Sync = new SyncEngine(Storage, workDir, Config.DbRelativeFolder);
        var pullResult = await Sync.PullBeforeOpenAsync();

        if (pullResult.HasConflict)
        {
            await HandleSyncConflictInteractiveAsync(pullResult.StatusMessage);
        }
        else if (pullResult.IsOffline && IsRemoteConfigured)
        {
            WasOffline = true;
            if (!File.Exists(Sync.LocalDbPath))
                throw new InvalidOperationException("SharePoint ist aktuell nicht erreichbar und es liegt noch kein lokaler Zwischenstand auf diesem PC vor.");

            MessageBox.Show(
                "Hinweis: Der Online-Speicher (SharePoint) ist aktuell nicht erreichbar.\n\n" +
                "Du arbeitest jetzt im Offline-Modus auf deinem lokalen Zwischenstand weiter. " +
                "Sobald wieder eine Verbindung besteht, werden deine Änderungen automatisch abgeglichen.",
                "Offline-Arbeitsmodus aktiv",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }

        Db = new KasseDbContext(Sync.LocalDbPath, masterPassword);
        Db.InitializeSchema();

        Repo = new KasseRepository(Db);
        ReceiptStorage = new ReceiptStorageService(Repo, Storage, Config);
        Matcher = new ReceiptMatcherService(Repo);
        Exporter = new AuditExportService(Repo, Storage);

        if (!pullResult.IsOffline)
            SyncOrgSettingsWithDatabase();
    }

    public static async Task HandleSyncConflictInteractiveAsync(string details)
    {
        if (Sync == null) return;
        var choice = MessageBox.Show(
            $"Abgleich-Hinweis zur Vereins-Datenbank:\n\n{details}\n\n" +
            "• JA = Deinen LOKALEN Stand auf den Server hochladen (Server-Stand wird vorher lokal als Backup gesichert)\n" +
            "• NEIN = Den SERVER-Stand übernehmen (dein lokaler Stand wird vorher lokal als Backup gesichert)",
            "Datenbank-Abgleich erforderlich",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        await Sync.ResolveConflictAsync(choice == MessageBoxResult.Yes
            ? SyncConflictResolution.KeepLocalAndOverwriteRemote
            : SyncConflictResolution.DiscardLocalAndUseRemote);
    }

    private static void SyncOrgSettingsWithDatabase()
    {
        if (Repo == null) return;
        string localSnapshot = JsonSerializer.Serialize(new
        {
            Config.VereinName,
            Config.DbRelativeFolder,
            Config.InboxRelativeFolder,
            Config.ExpensePathTemplate,
            Config.IncomePathTemplate,
            Config.ReceiptFileNameTemplate,
            Config.DocumentTypes,
            Config.Departments,
            Config.Categories
        });

        var dbProbe = new AppConfig();
        if (Repo.LoadSharedOrgSettingsInto(dbProbe))
        {
            string dbSnapshot = JsonSerializer.Serialize(new
            {
                dbProbe.VereinName,
                dbProbe.DbRelativeFolder,
                dbProbe.InboxRelativeFolder,
                dbProbe.ExpensePathTemplate,
                dbProbe.IncomePathTemplate,
                dbProbe.ReceiptFileNameTemplate,
                dbProbe.DocumentTypes,
                dbProbe.Departments,
                dbProbe.Categories
            });

            if (localSnapshot != dbSnapshot)
            {
                if (!Config.IsInitialSetupCompleted)
                {
                    Repo.LoadSharedOrgSettingsInto(Config);
                    SaveConfig(Config);
                    return;
                }

                var choice = MessageBox.Show(
                    "In der Vereins-Datenbank liegen abweichende Ordner-/Kategorien-Einstellungen vor.\n\n" +
                    "• JA = Einstellungen aus der Datenbank übernehmen (empfohlen)\n" +
                    "• NEIN = Lokale Einstellungen dieses PCs behalten",
                    "Einstellungs-Abgleich",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);

                if (choice == MessageBoxResult.Yes)
                {
                    Repo.LoadSharedOrgSettingsInto(Config);
                    SaveConfig(Config);
                }
                else
                {
                    Repo.SaveSharedOrgSettings(Config, CurrentActor);
                }
            }
        }
        else
        {
            Repo.SaveSharedOrgSettings(Config, CurrentActor);
        }
    }

    public static async Task<bool> RefreshStorageTokenIfNeededAsync(bool interactive = true)
    {
        if (Config.StorageMode != StorageMode.SharePointGraph) return true;
        if (!NetworkInterface.GetIsNetworkAvailable()) return false;

        try
        {
            string freshToken = interactive
                ? await Ms365Auth.AcquireTokenSilentOrInteractiveAsync(Config.Ms365ClientId, Config.Ms365TenantId, Config.Ms365UserEmail)
                : await Ms365Auth.AcquireTokenSilentOnlyAsync(Config.Ms365ClientId, Config.Ms365TenantId, Config.Ms365UserEmail);

            if (string.IsNullOrWhiteSpace(freshToken)) return false;

            Storage = new SharePointGraphStorage(freshToken, Config.SharePointSubFolder, Config.SharePointDriveId);
            if (Sync != null)
            {
                string workDir = Path.Combine(AppDataFolder, "WorkCache");
                Sync = new SyncEngine(Storage, workDir, Config.DbRelativeFolder);
            }
            if (Repo != null)
            {
                ReceiptStorage = new ReceiptStorageService(Repo, Storage, Config);
                Exporter = new AuditExportService(Repo, Storage);
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Erzeugt die interaktive HTML-Finanzübersicht und lädt sie in den konfigurierten Zielordner hoch.</summary>
    public static async Task<bool> ExportInteractiveHtmlReportAsync(bool forceEvenIfUnchanged = false)
    {
        string targetFolder = Config.HtmlReportRelativeFolder?.Trim().Trim('/') ?? "";
        if (string.IsNullOrWhiteSpace(targetFolder) || Repo == null || Storage == null)
            return false;

        long latestSeq = Repo.GetAllAuditLogs().LastOrDefault()?.SequenceNumber ?? 0;
        if (!forceEvenIfUnchanged && latestSeq == Config.LastHtmlReportAuditSeq)
            return false;

        await RefreshStorageTokenIfNeededAsync(interactive: false);
        int year = DateTime.Today.Year;
        var allTx = Repo.SearchTransactions(null);
        var yearTx = allTx.Where(t => t.BookingDate.Year == year).ToList();

        // Nur die kompakten Beleg-Nummern (z. B. B0001) übergeben – ohne Dateipfad/Link
        var txLinks = new System.Collections.Generic.Dictionary<string, System.Collections.Generic.List<string>>();
        foreach (var tx in yearTx)
        {
            var ids = Repo.GetAttachmentsForTransaction(tx.Id)
                .Where(a => a.Status == AttachmentStatus.Active)
                .Select(a =>
                {
                    var m = System.Text.RegularExpressions.Regex.Match(a.RelativeFilePath, @"\b(B\d{3,})\b");
                    return m.Success ? m.Groups[1].Value : "Beleg";
                })
                .Distinct()
                .ToList();
            if (ids.Count > 0) txLinks[tx.Id] = ids;
        }

        string html = KassenBlick.Core.Export.InteractiveHtmlReportBuilder.BuildReportHtml(
            Config.VereinName, year, Repo.GetAllBankAccountsIncludingInactive(), yearTx, allTx, txLinks);

        string relHtmlPath = $"{targetFolder}/Kassenbericht_{year}_Interaktiv.html";
        var bom = System.Text.Encoding.UTF8.GetPreamble();
        var body = System.Text.Encoding.UTF8.GetBytes(html);
        byte[] payload = new byte[bom.Length + body.Length];
        Buffer.BlockCopy(bom, 0, payload, 0, bom.Length);
        Buffer.BlockCopy(body, 0, payload, bom.Length, body.Length);

        await Storage.WriteFileBytesAsync(relHtmlPath, payload);
        Config.LastHtmlReportAuditSeq = latestSeq;
        SaveConfig(Config);
        return true;
    }
}
