using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace KassenBlick.Core.Security;

public partial class VaultService
{
    private record BankPinVaultItem(string EncryptedPinBase64, DateTime ExpiresAtUtc);

    private string BankPinVaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "KassenBlick",
        "bank_pins.dat");

    public void SaveBankPinFor7Days(string accountOrUserKey, string plainPin)
    {
        var map = LoadBankPinMap();
        byte[] raw = Encoding.UTF8.GetBytes(plainPin);
        byte[] protectedBytes = ProtectedData.Protect(raw, null, DataProtectionScope.CurrentUser);

        map[accountOrUserKey] = new BankPinVaultItem(
            Convert.ToBase64String(protectedBytes),
            DateTime.UtcNow.AddDays(7));

        Directory.CreateDirectory(Path.GetDirectoryName(BankPinVaultPath)!);
        File.WriteAllText(BankPinVaultPath, JsonSerializer.Serialize(map));
    }

    public string? GetValidBankPin(string accountOrUserKey)
    {
        var map = LoadBankPinMap();
        if (!map.TryGetValue(accountOrUserKey, out var item))
            return null;

        if (DateTime.UtcNow > item.ExpiresAtUtc)
        {
            RemoveBankPin(accountOrUserKey);
            return null;
        }

        try
        {
            byte[] protectedBytes = Convert.FromBase64String(item.EncryptedPinBase64);
            byte[] raw = ProtectedData.Unprotect(protectedBytes, null, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(raw);
        }
        catch
        {
            return null;
        }
    }

    public void RemoveBankPin(string accountOrUserKey)
    {
        var map = LoadBankPinMap();
        if (map.Remove(accountOrUserKey))
            File.WriteAllText(BankPinVaultPath, JsonSerializer.Serialize(map));
    }

    private Dictionary<string, BankPinVaultItem> LoadBankPinMap()
    {
        if (!File.Exists(BankPinVaultPath)) return new();
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, BankPinVaultItem>>(File.ReadAllText(BankPinVaultPath)) ?? new();
        }
        catch
        {
            return new();
        }
    }
    public void ClearAllBankPins()
    {
        if (File.Exists(BankPinVaultPath))
            File.Delete(BankPinVaultPath);
    }
}
