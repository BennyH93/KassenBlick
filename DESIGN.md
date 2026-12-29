# KassenBlick – Design System (`DESIGN.md`)

Dieses Dokument beschreibt die verbindlichen Design-Tokens, Farben, Typografie- und UI-Regeln für alle WPF-Fenster und Dialoge in `KassenBlick.UI`.

## 1. Dynamische Theme-Ressourcen (`ThemeManager.cs` & `App.xaml`)
Alle primären Akzent-, Header- und Button-Flächen müssen über `DynamicResource` gebunden werden (keine hartcodierten Akzent-Hexwerte in XAML):

| Resource-Key | Zweck | Standard (`ModernBlue`) |
|---|---|---|
| `ThemeHeaderBrush` | Fenster-/Dialog-Kopfzeile, dunkler Header-Balken | `#172554` |
| `ThemePrimaryBrush` | Primäre Aktionsbuttons, aktiver Fokusrahmen | `#2563EB` |
| `ThemePrimaryForegroundBrush` | Text/Icons auf `ThemePrimaryBrush` | `#FFFFFF` |
| `ThemeSaveBrush` | Hervorgehobene Speicher-/Festschreibungs-Aktionen | `#DC2626` |
| `ThemeSoftBgBrush` | Sanfte Info-/Bereichs-Karten (`CornerRadius="8"`) | `#EFF6FF` |
| `ThemeSoftBorderBrush` | Rahmen für `ThemeSoftBgBrush` | `#BFDBFE` |
| `ThemeAccentTextBrush` | Akzent-Text, Links, Sektions-Überschriften | `#1D4ED8` |
| `ThemeSuccessBrush` | Positive Status-/Bestätigungsindikatoren | `#16A34A` |

## 2. Neutrale UI-Palette
- **Fenster-Hintergrund:** `#F1F5F9` (helles Slate)
- **Karten-/Panel-Hintergrund:** `#FFFFFF` mit Rahmen `#E2E8F0` (`BorderThickness="1"`, `CornerRadius="8"`)
- **Primärtext:** `#0F172A`
- **Sekundärtext / Labels:** `#475569`
- **Gedämpfter Text / Hinweise:** `#64748B`
- **Eingabefeld-Rahmen:** `#CBD5E1` (Hover: `#94A3B8`, Fokus: `ThemePrimaryBrush`)
- **Sekundär-Button:** Hintergrund `#E2E8F0`, Text `#1E293B`

## 3. Typografie & Abstände
- **Schriftart:** `Segoe UI` (global über `Window`-Style in `App.xaml`, `ClearType` & `Display`-Formatting)
- **Monospace (IBAN, Beträge, Versions-Badges, Nummern):** `Consolas`
- **Fenster-/Dialog-Padding:** `18` bis `20` px außen; `12` bis `16` px in Cards
- **Eckenradien:** `CornerRadius="6"` für Buttons, TextBoxen, ComboBoxen; `CornerRadius="8"` für Cards/Container

## 4. Konventionen für neue Fenster & Dialoge
- Jedes Fenster/Dialog wird als XAML + Code-Behind umgesetzt (keine reinen C#-`new Window()`-Konstrukte).
- Einheitliche Kopfzeile mit `ThemeHeaderBrush` (oder klarem Titel-Header) und klarer Fußzeile mit rechtsbündigen Aktionsbuttons (`Abbrechen`/`Schließen` links, Primäraktion rechts mit `IsDefault="True"`).
- Eingabefelder nutzen `ClearableTextBoxStyle` für such-/editierbare Textfelder oder den globalen `TextBox`/`ComboBox`-Style aus `App.xaml`.
