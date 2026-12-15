using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace KassenBlick.Core.Security;

public partial class VaultService
{
    private readonly string _vaultFilePath;

    private class VaultPayload
    {
        public string MasterPassword { get; set; } = "";
        public string PinHash { get; set; } = "";
        public DateTime ExpiresAtUtc { get; set; }
    }

    public VaultService(string? customAppDataFolder = null)
    {
        string baseDir = customAppDataFolder ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "KassenBlick");
        Directory.CreateDirectory(baseDir);
        _vaultFilePath = Path.Combine(baseDir, "vault.dat");
    }

    public bool HasValidCachedSession()
    {
        var payload = TryLoadPayload();
        return payload != null && payload.ExpiresAtUtc > DateTime.UtcNow && !string.IsNullOrEmpty(payload.MasterPassword);
    }

    public void SaveSessionFor7Days(string masterPassword, string appPin)
    {
        var payload = new VaultPayload
        {
            MasterPassword = masterPassword,
            PinHash = ComputeSha256(appPin),
            ExpiresAtUtc = DateTime.UtcNow.AddDays(7)
        };
        SavePayload(payload);
    }

    /// <summary>
    /// Entsperrt innerhalb von 7 Tagen Inaktivität und verlängert die Frist gleitend um weitere 7 Tage.
    /// </summary>
    public string? UnlockWithPin(string appPin)
    {
        var payload = TryLoadPayload();
        if (payload == null || payload.ExpiresAtUtc <= DateTime.UtcNow)
            return null;

        if (payload.PinHash != ComputeSha256(appPin))
            return null;

        payload.ExpiresAtUtc = DateTime.UtcNow.AddDays(7);
        SavePayload(payload);
        return payload.MasterPassword;
    }

    /// <summary>
    /// Reaktiviert nach Master-Passwort-Login die bestehende App-PIN wieder für 7 Tage (falls vorhanden).
    /// </summary>
    public void RefreshOrUpdateMasterPassword(string masterPassword)
    {
        var payload = TryLoadPayload();
        if (payload == null || string.IsNullOrEmpty(payload.PinHash)) return;

        payload.MasterPassword = masterPassword;
        payload.ExpiresAtUtc = DateTime.UtcNow.AddDays(7);
        SavePayload(payload);
    }

    public void UpdateCachedMasterPassword(string newMasterPassword) => RefreshOrUpdateMasterPassword(newMasterPassword);

    public bool UpdateAppPin(string currentMasterPassword, string newAppPin)
    {
        var payload = TryLoadPayload();
        string master = (payload != null && !string.IsNullOrEmpty(payload.MasterPassword))
            ? payload.MasterPassword
            : currentMasterPassword;

        if (string.IsNullOrEmpty(master)) return false;
        SaveSessionFor7Days(master, newAppPin);
        return true;
    }

    public void ClearSession()
    {
        if (File.Exists(_vaultFilePath))
            File.Delete(_vaultFilePath);
    }

    private void SavePayload(VaultPayload payload)
    {
        byte[] plainBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload));
        byte[] protectedBytes = ProtectedData.Protect(plainBytes, null, DataProtectionScope.CurrentUser);
        File.WriteAllBytes(_vaultFilePath, protectedBytes);
    }

    private VaultPayload? TryLoadPayload()
    {
        try
        {
            if (!File.Exists(_vaultFilePath)) return null;
            byte[] protectedBytes = File.ReadAllBytes(_vaultFilePath);
            byte[] plainBytes = ProtectedData.Unprotect(protectedBytes, null, DataProtectionScope.CurrentUser);
            return JsonSerializer.Deserialize<VaultPayload>(Encoding.UTF8.GetString(plainBytes));
        }
        catch { return null; }
    }

    public static string ComputeSha256(string input) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input)));

    public static string ComputeFileSha256(string filePath)
    {
        using var stream = File.OpenRead(filePath);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
}
