using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using KassenBlick.Core.Database;
using KassenBlick.Core.Models;
using libfintx.FinTS;
using libfintx.FinTS.Data;

namespace KassenBlick.Core.Banking;

public class DiscoveredBankAccount
{
    public string Iban { get; init; } = "";
    public string AccountNumber { get; init; } = "";
    public string Bic { get; init; } = "";
    public string Blz { get; init; } = "";
    public string BankName { get; init; } = "";
    public string FinTsUrl { get; init; } = "";
    public string FinTsUserId { get; init; } = "";
    public string AccountLabel { get; set; } = "";
    public string OwnerName { get; init; } = "";
    public bool IsAlreadyInDatabase { get; init; }
    public bool IsSelected { get; set; }
    public string? ExistingDatabaseId { get; init; }
}

public class FinTsAccountDiscoveryService
{
    private readonly KasseRepository _repo;

    public FinTsAccountDiscoveryService(KasseRepository repo)
    {
        _repo = repo;
    }

    public async Task<List<DiscoveredBankAccount>> DiscoverAccountsAsync(
        BankCatalogEntry bank,
        string userId,
        string pin,
        Func<string, Task<string>> promptTanCallback)
    {
        string targetUrl = string.IsNullOrWhiteSpace(bank.FinTsUrl)
            ? BankCatalogService.InferFinTsUrlFromBlz(bank.Blz)
            : bank.FinTsUrl.Trim();

        if (string.IsNullOrWhiteSpace(targetUrl))
            throw new InvalidOperationException($"Für {bank.BankName} (BLZ {bank.Blz}) ist keine FinTS-Server-URL hinterlegt.");

        var details = new ConnectionDetails
        {
            Blz = int.Parse(bank.Blz),
            Url = targetUrl,
            Bic = bank.Bic,
            UserId = userId.Trim(),
            Pin = pin,
            HbciVersion = 300
        };

        try
        {
            var client = new FinTsClient(details);
            var tanDialog = new TANDialog(async dialog =>
            {
                string info = string.Join("\n", dialog.DialogResult.Messages.Select(m => $"{m.Code}: {m.Message}"));
                return await promptTanCallback(info);
            });

            var sync = await client.Synchronization();
            if (!sync.IsSuccess)
            {
                string err = string.Join("\n", sync.Messages.Select(m => $"{m.Code}: {m.Message}"));
                throw new InvalidOperationException($"Bank-Anmeldung fehlgeschlagen (URL: {targetUrl}):\n{err}");
            }

            var tanModes = ExtractAllowedTanModes(sync.Messages);
            if (tanModes.Count > 0)
                client.HIRMS = tanModes[0];

            var accountsResult = await client.Accounts(tanDialog);
            if (!accountsResult.IsSuccess || accountsResult.Data == null)
            {
                string err = string.Join("\n", accountsResult.Messages.Select(m => $"{m.Code}: {m.Message}"));
                throw new InvalidOperationException("Kontenabruf fehlgeschlagen:\n" + err);
            }

            var existingAccounts = _repo.GetAllBankAccounts();
            var discovered = new List<DiscoveredBankAccount>();

            foreach (var acc in accountsResult.Data)
            {
                string cleanIban = (acc.AccountIban ?? "").Replace(" ", "").ToUpperInvariant();
                string accNum = (acc.AccountNumber ?? "").Trim();
                if (string.IsNullOrWhiteSpace(cleanIban) && string.IsNullOrWhiteSpace(accNum))
                    continue;

                var match = existingAccounts.FirstOrDefault(e =>
                    (!string.IsNullOrWhiteSpace(cleanIban) && e.Iban.Replace(" ", "").Equals(cleanIban, StringComparison.OrdinalIgnoreCase)) ||
                    (!string.IsNullOrWhiteSpace(accNum) && e.Iban.EndsWith(accNum)));

                string rawType = string.IsNullOrWhiteSpace(acc.AccountType) ? "Konto" : acc.AccountType.Trim();
                string defaultLabel = match != null ? match.DisplayName : $"{bank.BankName} – {rawType} ({cleanIban})";

                discovered.Add(new DiscoveredBankAccount
                {
                    Iban = cleanIban,
                    AccountNumber = accNum,
                    Bic = string.IsNullOrWhiteSpace(acc.AccountBic) ? bank.Bic : acc.AccountBic.Trim().ToUpperInvariant(),
                    Blz = bank.Blz,
                    BankName = bank.BankName,
                    FinTsUrl = targetUrl,
                    FinTsUserId = userId.Trim(),
                    AccountLabel = defaultLabel,
                    OwnerName = (acc.AccountOwner ?? "").Trim(),
                    IsAlreadyInDatabase = match != null,
                    IsSelected = match != null,
                    ExistingDatabaseId = match?.Id
                });
            }

            return discovered;
        }
        catch (Exception ex)
        {
            string inner = ex.InnerException != null ? $"\nDetails: {ex.InnerException.Message}" : "";
            throw new InvalidOperationException($"{ex.Message} (Server: {targetUrl}){inner}", ex);
        }
    }

    private static List<string> ExtractAllowedTanModes(IEnumerable<HBCIBankMessage> messages)
    {
        var list = new List<string>();
        foreach (var msg in messages.Where(m => m.Code == "3920"))
        {
            foreach (Match m in Regex.Matches(msg.Message, @"\b\d{3}\b"))
                if (!list.Contains(m.Value)) list.Add(m.Value);
        }
        return list;
    }
}
