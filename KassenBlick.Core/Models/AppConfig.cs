using System.Collections.Generic;

namespace KassenBlick.Core.Models;

public enum StorageMode
{
    LocalFolder,
    SharePointGraph
}

public class AppConfig
{
    // Multi-Vereins-Stammdaten
    public string VereinName { get; set; } = "Mein Verein";
    public string ActorDisplayName { get; set; } = "";
    public string LogoRelativePath { get; set; } = "";
    public string KassiererName { get; set; } = "";
    // Schreibweisen, Aliasse & E-Mail-Domains der eigenen Organisation (kommagetrennt)
    public string OwnOrganizationAliases { get; set; } = "";

    // Konfigurierbare Ordner- & Dateinamen-Struktur (beliebig tief verschachtelbar)
    public string DbRelativeFolder { get; set; } = "";
    public string InboxRelativeFolder { get; set; } = "";
    public string ExpensePathTemplate { get; set; } = "ausgang/{Jahr}";
    public string IncomePathTemplate { get; set; } = "eingang/{Jahr}";
    public string ReceiptFileNameTemplate { get; set; } = "{BelegID} {Typ} {Partner} {RechnungsNr}";
    public List<string> DocumentTypes { get; set; } = new()
    {
        "Rechnung",
        "Gutschrift",
        "Quittung",
        "Spendenbescheinigung",
        "E-Mail",
        "Kontoauszug",
        "Vertrag",
        "Beleg"
    };
    public bool IsDarkMode { get; set; }

    // Speicher-Adapter (Kein OneDrive-Sync-Zwang!)
    public StorageMode StorageMode { get; set; } = StorageMode.LocalFolder;
    public string LocalBasePath { get; set; } = "";
    public string HtmlReportRelativeFolder { get; set; } = ""; // leer = Hauptordner der Vereinsablage
    public long LastHtmlReportAuditSeq { get; set; } = -1;


    // Optionale Microsoft 365 / SharePoint HTTPS-Einstellungen
    public string Ms365ClientId { get; set; } = "";
    public string Ms365UserEmail { get; set; } = "";
    public string Ms365TenantId { get; set; } = "";
    public string SharePointSiteId { get; set; } = "";
    public string SharePointDriveId { get; set; } = "";
    public string SharePointSubFolder { get; set; } = "KassenBlick";

    // Optionale Update-URL (z. B. Kreisverbands-Release-Feed)
    public string UpdateManifestUrl { get; set; } = "";

    // Konfigurierbarer Kontenrahmen (Sphären & Kategorien)
    public List<BookingCategory> Categories { get; set; } = BookingCategory.GetDefaultCategories();
    public List<string> Departments { get; set; } = new()
    {
        "Verein allgemein",
        "Jugendabteilung",
        "Veranstaltungen",
        "Verwaltung / Vorstand"
    };
    // Strukturierte Bereiche mit stabiler ID (für Statistik & Auswertungen)
    public List<DepartmentItem> DepartmentItems { get; set; } = DepartmentItem.GetDefaultDepartments();
    public bool IsInitialSetupCompleted { get; set; }
    public string UserDisplayName { get; set; } = "";
    public bool ShowFinTsDebugLog { get; set; } = false;
    public string ColorTheme { get; set; } = "RotBlauKlassik";
    public List<RecurringBookingRule> RecurringRules { get; set; } = new();





}

public class BookingCategory
{
    public string Id { get; set; } = "";
    public string Sphere { get; set; } = "Ideeller Bereich";
    public string Name { get; set; } = "";
    public bool IsActive { get; set; } = true;
    public string DisplayWithSphere => string.IsNullOrWhiteSpace(Sphere) ? Name : $"{Name} ({Sphere})";

    public static List<BookingCategory> GetDefaultCategories() => new()
    {
        new() { Id = "ID-01", Sphere = "Ideeller Bereich", Name = "Mitgliedsbeiträge" },
        new() { Id = "ID-02", Sphere = "Ideeller Bereich", Name = "Spenden & Zuwendungen" },
        new() { Id = "ID-03", Sphere = "Ideeller Bereich", Name = "Zuschüsse & Fördermittel" },
        new() { Id = "ID-04", Sphere = "Ideeller Bereich", Name = "Verwaltung, Büro & IT" },
        new() { Id = "ID-05", Sphere = "Ideeller Bereich", Name = "Aus- und Fortbildung" },
        new() { Id = "ID-06", Sphere = "Ideeller Bereich", Name = "Mitgliederpflege & Ehrungen" },
        new() { Id = "ZB-01", Sphere = "Zweckbetrieb", Name = "Satzungsgemäße Veranstaltungen & Kurse" },
        new() { Id = "ZB-02", Sphere = "Zweckbetrieb", Name = "Ausrüstung & Verbrauchsmaterial Zweckbetrieb" },
        new() { Id = "VV-01", Sphere = "Vermögensverwaltung", Name = "Zinserträge & Rücklagen" },
        new() { Id = "VV-02", Sphere = "Vermögensverwaltung", Name = "Vermietung & Verpachtung" },
        new() { Id = "WG-01", Sphere = "Wirtschaftlicher Geschäftsbetrieb", Name = "Feste, Bewirtung & Verkauf" },
        new() { Id = "WG-02", Sphere = "Wirtschaftlicher Geschäftsbetrieb", Name = "Sponsoring & Werbung" },
        new() { Id = "TR-01", Sphere = "Geldtransfer / Neutral", Name = "Geldtransfer / Umbuchung (eigenes Konto)" }
    };
}

public class DepartmentItem
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public bool IsActive { get; set; } = true;

    public static List<DepartmentItem> GetDefaultDepartments() => new()
    {
        new() { Id = "BER-01", Name = "Verein allgemein" },
        new() { Id = "BER-02", Name = "Jugendabteilung" },
        new() { Id = "BER-03", Name = "Veranstaltungen" },
        new() { Id = "BER-04", Name = "Verwaltung / Vorstand" }
    };
}

