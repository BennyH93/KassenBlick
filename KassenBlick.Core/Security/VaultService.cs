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

    /// <summary>
    /// Prüft, ob ein gültiger, noch nicht abgelaufener 7-Tage-Tresor auf diesem PC existiert.
    /// </summary>
    public bool HasValidCachedSession()
    {
        var payload = TryLoadPayload();
        return payload != null && payload.ExpiresAtUtc > DateTime.UtcNow && !string.IsNullOrEmpty(payload.MasterPassword);
    }

    /// <summary>
    /// Speichert das Master-Passwort + App-PIN für 7 Tage hardware-/benutzergebunden via Windows DPAPI.
    /// </summary>
    public void SaveSessionFor7Days(string masterPassword, string appPin)
    {
        var payload = new VaultPayload
        {
            MasterPassword = masterPassword,
            PinHash = ComputeSha256(appPin),
            ExpiresAtUtc = DateTime.UtcNow.AddDays(7)
        };

        byte[] plainBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload));
        byte[] protectedBytes = ProtectedData.Protect(plainBytes, null, DataProtectionScope.CurrentUser);
        File.WriteAllBytes(_vaultFilePath, protectedBytes);
    }

    /// <summary>
    /// Entsperrt das Master-Passwort innerhalb der 7 Tage mithilfe der kurzen App-PIN.
    /// </summary>
    public string? UnlockWithPin(string appPin)
    {
        var payload = TryLoadPayload();
        if (payload == null || payload.ExpiresAtUtc <= DateTime.UtcNow)
        {
            ClearSession();
            return null;
        }

        if (payload.PinHash != ComputeSha256(appPin))
            return null;

        return payload.MasterPassword;
    }
    /// <summary>
    /// Aktualisiert das gespeicherte Master-Passwort in einer noch gültigen 7-Tage-Sitzung.
    /// </summary>
    public void UpdateCachedMasterPassword(string newMasterPassword)
    {
        var payload = TryLoadPayload();
        if (payload == null || payload.ExpiresAtUtc <= DateTime.UtcNow) return;

        payload.MasterPassword = newMasterPassword;
        byte[] plainBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload));
        byte[] protectedBytes = ProtectedData.Protect(plainBytes, null, DataProtectionScope.CurrentUser);
        File.WriteAllBytes(_vaultFilePath, protectedBytes);
    }
    /// <summary>
    /// Ändert die kurze App-PIN einer bestehenden 7-Tage-Sitzung (oder legt sie neu an).
    /// </summary>
    public bool UpdateAppPin(string currentMasterPassword, string newAppPin)
    {
        var payload = TryLoadPayload();
        string master = (payload != null && payload.ExpiresAtUtc > DateTime.UtcNow && !string.IsNullOrEmpty(payload.MasterPassword))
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

    private VaultPayload? TryLoadPayload()
    {
        try
        {
            if (!File.Exists(_vaultFilePath)) return null;
            byte[] protectedBytes = File.ReadAllBytes(_vaultFilePath);
            byte[] plainBytes = ProtectedData.Unprotect(protectedBytes, null, DataProtectionScope.CurrentUser);
            return JsonSerializer.Deserialize<VaultPayload>(Encoding.UTF8.GetString(plainBytes));
        }
        catch
        {
            return null;
        }
    }

    public static string ComputeSha256(string input)
    {
        byte[] bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(bytes);
    }

    public static string ComputeFileSha256(string filePath)
    {
        using var stream = File.OpenRead(filePath);
        byte[] bytes = SHA256.HashData(stream);
        return Convert.ToHexString(bytes);
    }
}
