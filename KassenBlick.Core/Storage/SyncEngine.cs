using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading.Tasks;
using KassenBlick.Core.Database;

namespace KassenBlick.Core.Storage;

public enum SyncConflictResolution
{
    KeepLocalAndOverwriteRemote,
    DiscardLocalAndUseRemote,
    KeepBothAsBackup
}

public class SyncEngine
{
    private readonly IStorageProvider _remote;
    private readonly string _localWorkFolder;
    private readonly string _localDbPath;
    private readonly string _stateFilePath;
    private readonly string _dirtyFlagPath;
    private readonly string _remoteDbRelativePath;

    public SyncEngine(IStorageProvider remote, string localWorkFolder, string dbRelativeFolder = "")
    {
        _remote = remote;
        _localWorkFolder = localWorkFolder;
        Directory.CreateDirectory(localWorkFolder);
        _localDbPath = Path.Combine(localWorkFolder, "kasse.db");
        _stateFilePath = Path.Combine(localWorkFolder, "sync_state.txt");
        _dirtyFlagPath = Path.Combine(localWorkFolder, "pending_local_changes.flag");

        string cleanFolder = (dbRelativeFolder ?? "").Replace('\\', '/').Trim('/');
        _remoteDbRelativePath = string.IsNullOrEmpty(cleanFolder) ? "kasse.db" : $"{cleanFolder}/kasse.db";
    }

    public string LocalDbPath => _localDbPath;
    public bool IsOnline { get; private set; }
    public bool HasPendingLocalChanges => File.Exists(_dirtyFlagPath);
    public DateTime? LastSuccessfulSyncLocal { get; private set; }
    public string LastError { get; private set; } = "";

    public async Task<(bool HasConflict, bool IsOffline, string StatusMessage)> PullBeforeOpenAsync()
    {
        try
        {
            string? remoteTag = await _remote.GetFileETagOrHashAsync(_remoteDbRelativePath);
            string? lastKnownTag = File.Exists(_stateFilePath) ? await File.ReadAllTextAsync(_stateFilePath) : null;
            bool localExists = File.Exists(_localDbPath);

            IsOnline = true;
            LastError = "";

            if (remoteTag == null)
            {
                LastSuccessfulSyncLocal = DateTime.Now;
                return (false, false, localExists ? "Neue lokale Datenbank bereit." : "Neue Kasse wird erstellt.");
            }

            // Fall 1: Lokal noch nicht vorhanden -> direkt vom Server holen
            if (!localExists)
            {
                byte[] remoteBytes = await _remote.ReadFileBytesAsync(_remoteDbRelativePath);
                await File.WriteAllBytesAsync(_localDbPath, remoteBytes);
                await File.WriteAllTextAsync(_stateFilePath, remoteTag);
                ClearDirtyFlag();
                LastSuccessfulSyncLocal = DateTime.Now;
                return (false, false, "Vom Server geladen.");
            }

            // Fall 2: Lokal gibt es ungesendete Offline-Änderungen
            if (HasPendingLocalChanges)
            {
                if (remoteTag == lastKnownTag)
                {
                    // Online hat sich NICHTS geändert -> lokale Offline-Änderungen still hochladen!
                    var pushRes = await PushAfterSaveAsync();
                    return (pushRes.HasConflict, pushRes.IsOffline, "Offline-Änderungen wurden synchronisiert.");
                }
                return (true, false, "Sowohl lokal (offline) als auch auf dem Server wurden Änderungen vorgenommen.");
            }

            // Fall 3: Online ist unverändert -> einfach lokal weiterarbeiten
            if (remoteTag == lastKnownTag)
            {
                LastSuccessfulSyncLocal = DateTime.Now;
                return (false, false, "Synchronisiert.");
            }

            // Fall 4: Online gibt es einen neueren Stand (und lokal keine ungesendeten Änderungen) -> herunterladen
            byte[] latestBytes = await _remote.ReadFileBytesAsync(_remoteDbRelativePath);
            await File.WriteAllBytesAsync(_localDbPath, latestBytes);
            await File.WriteAllTextAsync(_stateFilePath, remoteTag);
            LastSuccessfulSyncLocal = DateTime.Now;
            return (false, false, "Aktueller Stand vom Server geladen.");
        }
        catch (Exception ex)
        {
            IsOnline = false;
            LastError = ex.Message;
            return (false, true, $"Server nicht erreichbar (Offline-Arbeitsmodus): {ex.Message}");
        }
    }

    public async Task<(bool HasConflict, bool IsOffline, string StatusMessage)> PushAfterSaveAsync()
    {
        KasseDbContext.ReleaseFileHandles();

        try
        {
            string? currentRemoteTag = await _remote.GetFileETagOrHashAsync(_remoteDbRelativePath);
            string? lastKnownTag = File.Exists(_stateFilePath) ? await File.ReadAllTextAsync(_stateFilePath) : null;

            if (currentRemoteTag != null && lastKnownTag != null && currentRemoteTag != lastKnownTag)
            {
                IsOnline = true;
                MarkDirtyFlag();
                return (true, false, "Speicher-Konflikt: Auf dem Server liegt eine neuere Datenbankversion vor.");
            }

            byte[] localBytes = await File.ReadAllBytesAsync(_localDbPath);
            await _remote.WriteFileBytesAsync(_remoteDbRelativePath, localBytes);

            string? newTag = await _remote.GetFileETagOrHashAsync(_remoteDbRelativePath);
            if (newTag != null)
                await File.WriteAllTextAsync(_stateFilePath, newTag);

            ClearDirtyFlag();
            IsOnline = true;
            LastError = "";
            LastSuccessfulSyncLocal = DateTime.Now;
            return (false, false, "Gespeichert & synchronisiert.");
        }
        catch (Exception ex)
        {
            IsOnline = false;
            LastError = ex.Message;
            MarkDirtyFlag();
            return (false, true, $"Lokal gespeichert (Server offline – wird nachgereicht): {ex.Message}");
        }
    }

    public async Task ResolveConflictAsync(SyncConflictResolution resolution)
    {
        KasseDbContext.ReleaseFileHandles();
        string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        string backupFolder = Path.Combine(_localWorkFolder, "KonfliktBackups");
        Directory.CreateDirectory(backupFolder);

        if (resolution == SyncConflictResolution.KeepLocalAndOverwriteRemote)
        {
            // Online-Stand vorher lokal sichern
            byte[] remoteBytes = await _remote.ReadFileBytesAsync(_remoteDbRelativePath);
            await File.WriteAllBytesAsync(Path.Combine(backupFolder, $"ServerStand_vor_Ueberschreiben_{stamp}.db"), remoteBytes);

            byte[] localBytes = await File.ReadAllBytesAsync(_localDbPath);
            await _remote.WriteFileBytesAsync(_remoteDbRelativePath, localBytes);
            string? newTag = await _remote.GetFileETagOrHashAsync(_remoteDbRelativePath);
            if (newTag != null) await File.WriteAllTextAsync(_stateFilePath, newTag);
            ClearDirtyFlag();
            IsOnline = true;
            LastSuccessfulSyncLocal = DateTime.Now;
        }
        else if (resolution == SyncConflictResolution.DiscardLocalAndUseRemote)
        {
            // Lokalen Stand vorher sichern
            if (File.Exists(_localDbPath))
                File.Copy(_localDbPath, Path.Combine(backupFolder, $"LokalerStand_vor_Verwerfen_{stamp}.db"), overwrite: true);

            byte[] remoteBytes = await _remote.ReadFileBytesAsync(_remoteDbRelativePath);
            await File.WriteAllBytesAsync(_localDbPath, remoteBytes);
            string? newTag = await _remote.GetFileETagOrHashAsync(_remoteDbRelativePath);
            if (newTag != null) await File.WriteAllTextAsync(_stateFilePath, newTag);
            ClearDirtyFlag();
            IsOnline = true;
            LastSuccessfulSyncLocal = DateTime.Now;
        }
    }

    private void MarkDirtyFlag() => File.WriteAllText(_dirtyFlagPath, DateTime.UtcNow.ToString("O"));
    private void ClearDirtyFlag() { if (File.Exists(_dirtyFlagPath)) File.Delete(_dirtyFlagPath); }
}
