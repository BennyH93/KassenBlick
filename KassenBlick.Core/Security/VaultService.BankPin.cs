using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace KassenBlick.Core.Security;

public enum BankCredentialState { NotConfigured, LockedExpired, Unlocked }

public record LocalBankCredentialStatus(
    BankCredentialState State,
    string UserId,
    string? PlainPin,
    bool RememberPinEnabled);

public partial class VaultService
{
    private record BankLoginVaultItem(
        string UserId,
        string EncryptedPinBase64,
        bool RememberPin,
        DateTime ExpiresAtUtc);

    private string BankLoginVaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "KassenBlick",
        "bank_logins.dat");

    public void SaveLocalBankLogin(string blz, string userId, string? plainPin, bool rememberFor7Days)
    {
        var map = LoadBankLoginMap();
        string encPin = "";
        if (rememberFor7Days && !string.IsNullOrEmpty(plainPin))
        {
            byte[] protectedBytes = ProtectedData.Protect(Encoding.UTF8.GetBytes(plainPin), null, DataProtectionScope.CurrentUser);
            encPin = Convert.ToBase64String(protectedBytes);
        }

        map[blz.Trim()] = new BankLoginVaultItem(
            userId.Trim(),
            encPin,
            rememberFor7Days,
            DateTime.UtcNow.AddDays(7));

        SaveBankLoginMap(map);
    }

    public LocalBankCredentialStatus GetLocalBankLoginStatus(string blz)
    {
        var map = LoadBankLoginMap();
        if (!map.TryGetValue(blz.Trim(), out var item) || string.IsNullOrWhiteSpace(item.UserId))
            return new LocalBankCredentialStatus(BankCredentialState.NotConfigured, "", null, false);

        if (DateTime.UtcNow > item.ExpiresAtUtc)
        {
            // Nach >7 Tagen Inaktivität: PIN sperren/löschen, aber UserId für schnelles Entsperren behalten
            if (!string.IsNullOrEmpty(item.EncryptedPinBase64))
            {
                map[blz.Trim()] = item with { EncryptedPinBase64 = "" };
                SaveBankLoginMap(map);
            }
            return new LocalBankCredentialStatus(BankCredentialState.LockedExpired, item.UserId, null, item.RememberPin);
        }

        if (item.RememberPin && !string.IsNullOrEmpty(item.EncryptedPinBase64))
        {
            try
            {
                byte[] raw = ProtectedData.Unprotect(Convert.FromBase64String(item.EncryptedPinBase64), null, DataProtectionScope.CurrentUser);
                return new LocalBankCredentialStatus(BankCredentialState.Unlocked, item.UserId, Encoding.UTF8.GetString(raw), true);
            }
            catch { }
        }

        return new LocalBankCredentialStatus(BankCredentialState.LockedExpired, item.UserId, null, item.RememberPin);
    }

    public void TouchLocalBankLogin(string blz)
    {
        var map = LoadBankLoginMap();
        if (!map.TryGetValue(blz.Trim(), out var item)) return;
        map[blz.Trim()] = item with { ExpiresAtUtc = DateTime.UtcNow.AddDays(7) };
        SaveBankLoginMap(map);
    }

    public void LockOrClearBankPin(string blz)
    {
        var map = LoadBankLoginMap();
        if (!map.TryGetValue(blz.Trim(), out var item)) return;
        map[blz.Trim()] = item with { EncryptedPinBase64 = "", ExpiresAtUtc = DateTime.UtcNow.AddDays(-1) };
        SaveBankLoginMap(map);
    }

    public void ClearAllBankPins()
    {
        var map = LoadBankLoginMap();
        foreach (var key in new List<string>(map.Keys))
            map[key] = map[key] with { EncryptedPinBase64 = "", ExpiresAtUtc = DateTime.UtcNow.AddDays(-1) };
        SaveBankLoginMap(map);
    }

    private Dictionary<string, BankLoginVaultItem> LoadBankLoginMap()
    {
        if (!File.Exists(BankLoginVaultPath)) return new();
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, BankLoginVaultItem>>(File.ReadAllText(BankLoginVaultPath)) ?? new();
        }
        catch { return new(); }
    }

    private void SaveBankLoginMap(Dictionary<string, BankLoginVaultItem> map)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(BankLoginVaultPath)!);
        File.WriteAllText(BankLoginVaultPath, JsonSerializer.Serialize(map));
    }
}
