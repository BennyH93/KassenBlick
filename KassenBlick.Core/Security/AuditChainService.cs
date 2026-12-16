using System;
using System.Collections.Generic;
using System.Globalization;
using KassenBlick.Core.Models;

namespace KassenBlick.Core.Security;

public static class AuditChainService
{
    public static string ComputeEntryHash(AuditLogEntry entry)
    {
        string raw = string.Join("|",
            entry.SequenceNumber.ToString(CultureInfo.InvariantCulture),
            entry.TimestampUtc.ToString("O", CultureInfo.InvariantCulture),
            entry.Actor,
            entry.Action,
            entry.EntityType,
            entry.EntityId,
            entry.DetailsJson,
            entry.PreviousHash);

        return VaultService.ComputeSha256(raw);
    }

    public static (bool IsValid, string Message) VerifyChain(IReadOnlyList<AuditLogEntry> entries)
    {
        string expectedPrevHash = "GENESIS";

        for (int i = 0; i < entries.Count; i++)
        {
            var item = entries[i];
            if (item.PreviousHash != expectedPrevHash)
                return (false, $"Kettenbruch bei Eintrag #{item.SequenceNumber}: Vorgänger-Hash stimmt nicht überein.");

            string recalculated = ComputeEntryHash(item);
            if (item.EntryHash != recalculated)
                return (false, $"Manipulation erkannt bei Eintrag #{item.SequenceNumber} ({item.Action}).");

            expectedPrevHash = item.EntryHash;
        }

        return (true, $"Integritätsprüfung erfolgreich: Alle {entries.Count} Audit-Einträge sind lückenlos verkettet und unverändert.");
    }
}
