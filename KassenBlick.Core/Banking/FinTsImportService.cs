using KassenBlick.Core.Database;
using KassenBlick.Core.Models;
using KassenBlick.Core.Security;
using libfintx.FinTS;
using libfintx.FinTS.Camt;
using libfintx.FinTS.Data;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace KassenBlick.Core.Banking;

public record BankSyncSummary(int ImportedCount, int SkippedDuplicates, decimal? UpdatedBalance, List<string> BankMessages, string RawDebugLog);

public class FinTsImportService
{
    private readonly KasseRepository _repo;

    public FinTsImportService(KasseRepository repo)
    {
        _repo = repo;
    }

    public async Task<BankSyncSummary> SyncAccountsForLoginAsync(
    List<BankAccount> accountsWithSameLogin,
    string finTsUserId,
    string onlineBankingPin,
    List<BookingCategory> categories,
    Func<string, Task<string>> promptTanCallback,
    string actor,
    int lookbackDays = 60)
    {
        var first = accountsWithSameLogin.First();
        var messages = new List<string>();
        var debugLog = new StringBuilder();

        string targetUrl = (first.FinTsUrl ?? "").Trim();
        if (string.IsNullOrWhiteSpace(targetUrl))
            throw new InvalidOperationException($"Für {first.BankName} (BLZ {first.Blz}) ist keine FinTS-Server-URL hinterlegt.");

        string firstCleanIban = first.Iban.Replace(" ", "").ToUpperInvariant();
        var details = new ConnectionDetails
        {
            Blz = int.Parse(first.Blz),
            Url = targetUrl,
            UserId = finTsUserId.Trim(),
            Pin = onlineBankingPin,
            HbciVersion = 300,
            Iban = firstCleanIban,
            Bic = first.Bic,
            Account = firstCleanIban.Length == 22 ? firstCleanIban.Substring(12, 10).TrimStart('0') : ""
        };

        var client = new FinTsClient(details);
        var tanDialog = new TANDialog(async dialog =>
        {
            string info = string.Join("\n", dialog.DialogResult.Messages.Select(m => $"{m.Code}: {m.Message}"));
            return await promptTanCallback(info);
        });

        var sync = await client.Synchronization();
        messages.AddRange(sync.Messages.Select(m => $"{m.Code}: {m.Message}"));
        debugLog.AppendLine("=== BANK-MELDUNGEN (SYNC) ===");
        messages.ForEach(m => debugLog.AppendLine(m));

        if (!sync.IsSuccess)
            throw new InvalidOperationException("Bank-Synchronisierung fehlgeschlagen:\n" + string.Join("\n", messages));

        var tanModes = ExtractAllowedTanModes(sync.Messages);
        if (tanModes.Count > 0)
            client.HIRMS = tanModes[0];

        int totalImported = 0;
        int totalDuplicates = 0;
        decimal? lastBalance = null;

        var learnedHistory = _repo.GetAllBankAccounts()
    .SelectMany(a => _repo.SearchTransactions(a.Id, null))
    .Where(t => !string.IsNullOrWhiteSpace(t.CategoryId))
    .ToList();
        var learner = new SmartLearningService(_repo, categories);

        foreach (var account in accountsWithSameLogin)
        {
            string cleanIban = account.Iban.Replace(" ", "").ToUpperInvariant();
            client.ConnectionDetails.Iban = cleanIban;
            client.ConnectionDetails.Bic = string.IsNullOrWhiteSpace(account.Bic) ? client.ConnectionDetails.Bic : account.Bic;
            client.ConnectionDetails.Account = cleanIban.Length == 22 ? cleanIban.Substring(12, 10).TrimStart('0') : "";

            debugLog.AppendLine($"\n================ KONTO: {account.DisplayName} ({cleanIban}) ================");

            var camt = await client.Transactions_camt(
                tanDialog,
                CamtVersion.Camt052,
                startDate: DateTime.Today.AddDays(-lookbackDays),
                endDate: DateTime.Today);

            foreach (var m in camt.Messages)
                debugLog.AppendLine($"Bank-Info: {m.Code} - {m.Message}");

            if (!camt.IsSuccess || camt.Data == null) continue;

            foreach (var statement in camt.Data)
            {
                debugLog.AppendLine($"Auszug Startsaldo: {statement.StartBalance} | Endsaldo: {statement.EndBalance}");
                foreach (var tx in statement.Transactions)
                {
                    var txRaw = new StringBuilder();
                    txRaw.AppendLine($"Abgerufen am: {DateTime.Now:dd.MM.yyyy HH:mm:ss} | Konto: {account.DisplayName} ({cleanIban})");
                    foreach (var prop in tx.GetType().GetProperties())
                        txRaw.AppendLine($"{prop.Name}: {prop.GetValue(tx)}");

                    debugLog.AppendLine("--- Roh-Umsatz ---");
                    debugLog.Append(txRaw);

                    var entry = new TransactionEntry
                    {
                        BankAccountId = account.Id,
                        BookingDate = tx.InputDate != default ? tx.InputDate : tx.ValueDate,
                        ValueDate = tx.ValueDate,
                        Amount = tx.Amount,
                        PartnerName = (tx.PartnerName ?? "").Trim(),
                        RawBankData = txRaw.ToString().Trim(),
                        Status = BookingStatus.Draft
                    };

                    SmartBankNormalizer.PopulateFromCamtTransaction(entry, tx);

                    string hash = BuildTransactionHash(cleanIban, tx.ValueDate, tx.Amount, entry.PartnerName, tx.Description ?? "");
                    entry.ExternalTransactionHash = hash;

                    if (_repo.TransactionExistsByExternalHash(hash))
                    {
                        _repo.EnrichExistingTransactionByHash(hash, entry);
                        totalDuplicates++;
                        continue;
                    }

                    learner.ApplyLearnedCategoryIfEmpty(entry, learnedHistory);
                    _repo.SaveTransaction(entry, actor);
                    totalImported++;
                }
            }

            lastBalance = camt.Data.LastOrDefault()?.EndBalance;
            if (lastBalance.HasValue)
            {
                account.CurrentBalance = lastBalance.Value;
                account.LastSyncedAt = DateTime.UtcNow;
                _repo.UpsertBankAccount(account, actor);
            }
        }

        return new BankSyncSummary(totalImported, totalDuplicates, lastBalance, messages, debugLog.ToString());
    }

    public static string BuildTransactionHash(string iban, DateTime valueDate, decimal amount, string partner, string purpose)
    {
        string raw = string.Join("|", iban, valueDate.ToString("yyyy-MM-dd"), amount.ToString("F2", CultureInfo.InvariantCulture), partner.Trim(), purpose.Trim());
        return VaultService.ComputeSha256(raw);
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
    private static string ExtractIbanFromText(string text)
    {
        var match = Regex.Match(text, @"\b([A-Z]{2}\d{2}[A-Z0-9]{11,30})\b");
        return match.Success ? match.Groups[1].Value : "";
    }

}
