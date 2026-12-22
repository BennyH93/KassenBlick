using System;

namespace KassenBlick.Core.Models;

public enum AccountType
{
    Girokonto,
    TagesgeldOderRuecklage,
    Barkasse
}

public class BankAccount
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string DisplayName { get; set; } = "Hauptkonto"; // z. B. "Volksbank Girokonto" oder "Handkasse Bereitschaft"
    public AccountType Type { get; set; } = AccountType.Girokonto;
    public int SortOrder { get; set; }
    /// <summary>Kehrt die Reihenfolge von Buchungen innerhalb desselben Buchungstages um (je nach Bank/Auszug).</summary>
    public bool ReverseSameDayOrder { get; set; }

    public string OfficialBankLabel { get; set; } = "";

    // Bankverbindung (bei Barkasse leer)
    public string Iban { get; set; } = "";
    public string Bic { get; set; } = "";
    public string Blz { get; set; } = "";
    public string BankName { get; set; } = "";
    public string FinTsUrl { get; set; } = "";
    public string FinTsUserId { get; set; } = ""; // Nur Anmeldename/VR-NetKey – NIEMALS die Bank-PIN speichern!

    // Aktueller Saldo & Stand
    public decimal CurrentBalance { get; set; }
    public DateTime? LastSyncedAt { get; set; }
    public bool IsActive { get; set; } = true;

    // Einheitliche Kennzeichnung: Automatischer Online-Abruf vs. Manuelle Kasse/Konto
    public bool IsAutomaticSync =>
        Type != AccountType.Barkasse &&
        !string.IsNullOrWhiteSpace(Blz);
    public bool IsManualAccount => !IsAutomaticSync;


    public string SyncModeIcon => IsAutomaticSync ? "🔄" : "✍️";

    public string SyncModeLabel => IsAutomaticSync
        ? "Automatischer Online-Abruf (FinTS)"
        : "Manuelles Konto / Handkasse (ohne Online-Abruf)";

    public string DisplayNameWithIcon => $"{SyncModeIcon} {DisplayName}";
}
