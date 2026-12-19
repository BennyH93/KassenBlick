# KassenBlick – Entwicklungs- & Release-Log

## [Aktueller Stand – Dezember 2026]
### Hinzugefügt
- **Windows-OCR & Dateinamen-Datum:** Gescannte PDFs und Fotos (JPG/PNG) werden offline über Windows-OCR ausgelesen; fehlende Belegdaten werden aus dem Dateinamen (`YYYY-MM-DD`) übernommen.
- **Smart-Matching bei Belegzuordnung:** Treffer-Ranking mit Prozent-Badge und Theme-Hervorhebung inkl. Rechtsform-Normalisierung (`GmbH & Co. KG`, `e.V.`, `AG` usw.).
- **Kundennummer-Feld (`CustomerNumber`):** Optionales Feld an Beleg und Buchung inkl. Auto-Erkennung, SQLite-Migration und Volltextsuche (`SearchIndex`).
- **ClearableTextBoxStyle:** Globaler Eingabefeld-Style mit `✕`-Löschbutton bei Hover.
- **Farbliche Zahlungsrichtung:** Sanfte Rot-/Grün-Hervorhebung bei Ausgabe/Einnahme in der Belegerfassung.

### Geändert
- **Festschreibe-Workflow:** Fehlende Angaben (Beleg, Bereich, Kategorie) zeigen einen Warnhinweis mit Bestätigungsoption statt einer harten Sperre, gefolgt von der finalen Sicherheitsabfrage.
- **Freigabefeld:** „Freigegeben durch“ ist nicht mehr als Pflichtfeld für den Abgelegt-Status (`IsFiled`) erforderlich.
- **Prüfungs-ZIP-Export:** Dauerbelege werden nur noch einmalig ins ZIP geschrieben und mehrfach verlinkt (keine `_2`-Duplikate).
