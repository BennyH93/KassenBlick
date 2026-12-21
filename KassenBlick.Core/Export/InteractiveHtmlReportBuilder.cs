using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using KassenBlick.Core.Models;

namespace KassenBlick.Core.Export;

public static class InteractiveHtmlReportBuilder
{
    public static string BuildReportHtml(
        string vereinName,
        int year,
        List<BankAccount> accounts,
        List<TransactionEntry> yearTransactions,
        List<TransactionEntry> allTransactionsBeforeYearEnd,
        Dictionary<string, List<string>> txBelegLinks)
    {
        var de = CultureInfo.GetCultureInfo("de-DE");
        var accountRows = new List<object>();
        decimal sumStart = 0m, sumEnd = 0m;

        foreach (var acc in accounts)
        {
            decimal afterYearDelta = allTransactionsBeforeYearEnd
                .Where(t => t.BankAccountId == acc.Id && t.BookingDate.Year > year).Sum(t => t.Amount);
            decimal yearDelta = yearTransactions
                .Where(t => t.BankAccountId == acc.Id).Sum(t => t.Amount);

            decimal endBal = acc.CurrentBalance - afterYearDelta;
            decimal startBal = endBal - yearDelta;
            sumStart += startBal;
            sumEnd += endBal;
            accountRows.Add(new { name = acc.DisplayName, start = startBal, end = endBal, diff = endBal - startBal });
        }

        var groupMap = new Dictionary<string, (decimal Out, decimal In, bool IsTransfer, bool IsDonation, bool IsUncat)>(StringComparer.OrdinalIgnoreCase);
        groupMap["Interne Umbuchungen"] = (0m, 0m, true, false, false);
        foreach (var tx in yearTransactions)
        {
            bool isTransfer = tx.Sphere.StartsWith("Geldtransfer", StringComparison.OrdinalIgnoreCase)
               || tx.Sphere.Contains("Umbuchung", StringComparison.OrdinalIgnoreCase);

            bool isDonation = tx.CategoryName.Contains("Spende", StringComparison.OrdinalIgnoreCase) && !tx.CategoryName.Contains("Blutspende", StringComparison.OrdinalIgnoreCase);
            bool isUncat = !isTransfer && !isDonation && string.IsNullOrWhiteSpace(tx.CategoryName);
            string label = isTransfer ? "Interne Umbuchungen"
                         : isDonation ? "Spenden"
                         : isUncat ? "Nicht kategorisiert"
                         : tx.CategoryName;

            if (!groupMap.TryGetValue(label, out var cur)) cur = (0m, 0m, isTransfer, isDonation, isUncat);
            if (tx.Amount < 0) cur.Out += Math.Abs(tx.Amount);
            else cur.In += tx.Amount;
            groupMap[label] = cur;
        }

        var categoryRows = groupMap
            .Select(kv => new { name = kv.Key, ausgaben = kv.Value.Out, einnahmen = kv.Value.In, saldo = kv.Value.In - kv.Value.Out, isTransfer = kv.Value.IsTransfer, isDonation = kv.Value.IsDonation, isUncat = kv.Value.IsUncat })
            .OrderBy(r => (r.isTransfer || r.isDonation) ? 2 : r.isUncat ? 1 : 0).ThenBy(r => r.name).ToList();


        var accNames = accounts.ToDictionary(a => a.Id, a => a.DisplayName);
        var runningByTxId = new Dictionary<string, decimal>();
        var nrByTxId = new Dictionary<string, int>();
        foreach (var acc in accounts)
        {
            decimal afterYearDelta = allTransactionsBeforeYearEnd.Where(t => t.BankAccountId == acc.Id && t.BookingDate.Year > year).Sum(t => t.Amount);
            var accTx = yearTransactions.Where(t => t.BankAccountId == acc.Id).OrderBy(t => t.BookingDate).ThenBy(t => t.CreatedAt).ToList();
            decimal run = (acc.CurrentBalance - afterYearDelta) - accTx.Sum(t => t.Amount);
            for (int i = 0; i < accTx.Count; i++)
            {
                run += accTx[i].Amount;
                runningByTxId[accTx[i].Id] = run;
                nrByTxId[accTx[i].Id] = i + 1;
            }
        }

        var journalRows = yearTransactions.Select(tx =>
        {
            var links = txBelegLinks.TryGetValue(tx.Id, out var f) ? f : new List<string>();
            var belegInfos = links.Select(raw =>
            {
                bool hasLink = raw.Contains('/') || raw.Contains('\\') || raw.Contains('.');
                string fileName = System.IO.Path.GetFileName(raw);
                var m = Regex.Match(fileName, @"\b(B\d{3,})\b");
                string bId = m.Success ? m.Groups[1].Value : "";
                return new { path = hasLink ? raw : "", fileName = hasLink ? fileName : "", belegId = bId };
            }).ToList();

            return new
            {
                nr = nrByTxId.TryGetValue(tx.Id, out int nIdx) ? nIdx : 0,
                date = tx.BookingDate.ToString("dd.MM.yyyy"),
                account = accNames.TryGetValue(tx.BankAccountId, out var n) ? n : "",
                partner = tx.PartnerName,
                purpose = tx.Purpose,
                notes = tx.InternalNotes,
                dept = tx.Department,
                sphere = tx.Sphere,
                cat = tx.CategoryName,
                invNo = tx.InvoiceNumber,
                amount = tx.Amount,
                saldo = runningByTxId.TryGetValue(tx.Id, out decimal rb) ? rb : 0m,
                belege = belegInfos
            };
        }).ToList();

        string jsonData = JsonSerializer.Serialize(new { verein = vereinName, year, sumStart, sumEnd, accounts = accountRows, categories = categoryRows, journal = journalRows });
        return HtmlTemplate
            .Replace("__VEREIN__", WebUtility.HtmlEncode(vereinName))
            .Replace("__YEAR__", year.ToString())
            .Replace("__STAND__", DateTime.Now.ToString("dd.MM.yyyy HH:mm", de))
            .Replace("__JSON__", jsonData);
    }
    private const string HtmlTemplate = """
<!DOCTYPE html>
<html lang="de">
<head>
<meta charset="utf-8"/>
<meta name="viewport" content="width=device-width, initial-scale=1.0"/>
<title>Kassenbericht __VEREIN__ – __YEAR__</title>
<style>
  * { box-sizing:border-box; -webkit-print-color-adjust:exact !important; print-color-adjust:exact !important; }
    html, body { max-width:100%; overflow-x:clip; font-family:'Segoe UI',system-ui,sans-serif; background:#f1f5f9; color:#0f172a; margin:0; padding:12px; }
  .wrap { max-width:1380px; margin:0 auto; width:100%; }
  .top { background:#1e293b; color:#fff; padding:14px 18px; border-radius:10px; display:flex; justify-content:space-between; align-items:center; flex-wrap:wrap; gap:10px; }
  .top h1 { margin:0; font-size:18px; }
  .builder { background:#fff; border:1px solid #cbd5e1; border-radius:10px; padding:10px 14px; margin:12px 0; display:flex; flex-wrap:wrap; gap:8px; align-items:center; }
  .builder label { display:flex; align-items:center; gap:6px; font-size:12.5px; font-weight:600; cursor:pointer; background:#f8fafc; padding:5px 9px; border-radius:6px; border:1px solid #e2e8f0; }
  .grid2 { display:grid; grid-template-columns:1.15fr 1fr; gap:14px; margin-bottom:14px; }
  .grid2 > div { min-width:0; }
  .card { background:#fff; border:1px solid #e2e8f0; border-radius:10px; padding:14px; box-shadow:0 1px 2px rgba(0,0,0,.04); min-width:0; overflow:hidden; }
  .card h2 { margin:0 0 10px 0; font-size:15px; border-bottom:1px solid #e2e8f0; padding-bottom:6px; }
  .tbl-wrap { width:100%; overflow-x:auto; -webkit-overflow-scrolling:touch; }
  table { width:100%; border-collapse:collapse; font-size:12.5px; }
  #cardJournal table { min-width:640px; }
  th, td { padding:6px 7px; border-bottom:1px solid #f1f5f9; text-align:left; vertical-align:top; }
  th { background:#f8fafc; font-weight:700; color:#334155; }
  .num { text-align:right; font-variant-numeric:tabular-nums; white-space:nowrap; }
  .pos { color:#059669; font-weight:600; }
  .neg { color:#dc2626; font-weight:600; }
  .sumrow td { font-weight:700; background:#ecfdf5; border-top:2px solid #10b981; }
  .special td { background:#f8fafc; font-style:italic; }
  .kpis { display:grid; grid-template-columns:repeat(3,1fr); gap:8px; margin-bottom:12px; }
  .kpi { background:#f8fafc; border:1px solid #e2e8f0; border-radius:8px; padding:9px 11px; min-width:0; }
  .kpi .lbl { font-size:11px; color:#64748b; font-weight:600; }
  .kpi .val { font-size:16px; font-weight:800; margin-top:2px; }
    .uncat td { background:#fffbeb !important; color:#92400e; font-weight:600; }
  .chart-stage { position:relative; height:245px; margin:14px 4px 0 64px; border-bottom:2px solid #94a3b8; border-left:1px solid #cbd5e1; }
  .grid-line { position:absolute; left:0; right:0; border-top:1px dashed #e2e8f0; pointer-events:none; }
  .grid-lbl { position:absolute; left:-62px; top:-8px; width:56px; text-align:right; font-size:10.5px; color:#64748b; font-variant-numeric:tabular-nums; }
  .chart-cols { position:absolute; inset:0; display:flex; align-items:flex-end; justify-content:space-around; padding:0 8px; gap:4px; }
  .bar-col { flex:1; height:100%; display:flex; align-items:flex-end; justify-content:center; min-width:22px; }
  .bars { display:flex; align-items:flex-end; justify-content:center; gap:3px; height:100%; width:100%; }
  .bar { width:13px; max-width:44%; border-radius:3px 3px 0 0; }
  .bar.out { background:#dc2626 !important; }
  .bar.in { background:#10b981 !important; }
  .chart-x-labels { display:flex; justify-content:space-around; margin-left:64px; padding:0 8px; gap:4px; height:96px; }
  .x-lbl-slot { flex:1; position:relative; min-width:22px; }
  .x-lbl-text { position:absolute; top:8px; right:45%; transform:rotate(-42deg); transform-origin:top right; white-space:nowrap; font-size:11px; font-weight:600; color:#334155; }
  .uncat td { background:#fffbeb !important; color:#92400e; font-weight:600; }
  .chart-stage { position:relative; height:245px; margin:14px 4px 0 64px; border-bottom:2px solid #94a3b8; border-left:1px solid #cbd5e1; }
  .grid-line { position:absolute; left:0; right:0; border-top:1px dashed #e2e8f0; pointer-events:none; }
  .grid-lbl { position:absolute; left:-62px; top:-8px; width:56px; text-align:right; font-size:10.5px; color:#64748b; font-variant-numeric:tabular-nums; }
  .chart-cols { position:absolute; inset:0; display:flex; align-items:flex-end; justify-content:space-around; padding:0 8px; gap:4px; }
  .bar-col { flex:1; height:100%; display:flex; align-items:flex-end; justify-content:center; min-width:22px; }
  .bars { display:flex; align-items:flex-end; justify-content:center; gap:3px; height:100%; width:100%; }
  .bar { width:13px; max-width:44%; border-radius:3px 3px 0 0; }
  .bar.out { background:#dc2626 !important; }
  .bar.in { background:#10b981 !important; }
  .chart-x-labels { display:flex; justify-content:space-around; margin-left:64px; padding:0 8px; gap:4px; height:96px; }
  .x-lbl-slot { flex:1; position:relative; min-width:22px; }
  .x-lbl-text { position:absolute; top:8px; right:45%; transform:rotate(-42deg); transform-origin:top right; white-space:nowrap; font-size:11px; font-weight:600; color:#334155; }

  .search { width:100%; max-width:340px; padding:7px 10px; border:1px solid #cbd5e1; border-radius:6px; font-size:13px; }
  .beleg-badge { display:inline-block; background:#e0f2fe; color:#0369a1; padding:3px 7px; border-radius:5px; text-decoration:none; font-size:11.5px; font-weight:600; margin:1px 0; border:1px solid #bae6fd; }
  .beleg-id { background:#0369a1; color:#fff; padding:1px 5px; border-radius:3px; font-family:Consolas,monospace; margin-right:4px; }
  .col-toggles { display:flex; flex-wrap:wrap; gap:6px; margin-bottom:8px; align-items:center; }
  .col-toggles button { background:#f1f5f9; border:1px solid #cbd5e1; border-radius:999px; padding:3px 10px; font-size:11.5px; font-weight:600; color:#334155; cursor:pointer; }
  .col-toggles button.active { background:#0f766e; border-color:#0f766e; color:#fff; }
  @media screen and (max-width:900px){ body { padding:8px; } .grid2 { grid-template-columns:1fr; } .kpis { grid-template-columns:1fr; } table { font-size:11.5px; } th, td { padding:5px 4px; } }
  @media screen and (max-width:768px){
    #cardJournal table { min-width:540px; }
    #cardJournal tr { display:flex; }
    #cardJournal th, #cardJournal td { flex:1 1 95px; min-width:85px; }
    #cardJournal .c-date { order:1; flex:0 0 78px; min-width:78px; }
    #cardJournal .c-amount { order:2; flex:0 0 88px; min-width:88px; text-align:right; }
    #cardJournal .c-partner { order:3; flex:1 1 135px; min-width:125px; }
    #cardJournal .c-purpose { order:4; flex:1 1 150px; min-width:140px; }
    #cardJournal .c-beleg { order:5; flex:0 0 110px; min-width:105px; }
    #cardJournal .c-cat { order:6; flex:0 0 105px; min-width:100px; }
    #cardJournal .c-acc { order:7; flex:1 1 140px; min-width:130px; }
  }
  @page { size: auto; margin: 8mm; }
    /* Zebra-Zeilen für bessere Lesbarkeit in allen Tabellen */
  tbody tr:nth-child(even) td { background:#f8fafc; }
  tbody tr.sumrow td { background:#ecfdf5 !important; }
  tbody tr.special td { background:#f1f5f9; }

    /* Tabellenkopf bleibt beim Runterscrollen oben am Browserfenster kleben */
  thead th {
      position: sticky;
      top: 0;
      z-index: 20;
      background: #f1f5f9;
      box-shadow: 0 2px 4px rgba(15, 23, 42, 0.08);
  }
  @media screen and (min-width: 901px) {
      #cardJournal, #cardJournal .tbl-wrap {
          overflow: visible !important;
      }
  }
  /* Tabellenkopf bleibt beim Runterscrollen oben am Browserfenster kleben */
  thead th {
      position: sticky;
      top: 0;
      z-index: 20;
      background: #f1f5f9;
      box-shadow: 0 2px 4px rgba(15, 23, 42, 0.08);
  }
  @media screen and (min-width: 901px) {
      #cardJournal, #cardJournal .tbl-wrap {
          overflow: visible !important;
      }
  }


  /* Druck-Layout: Seite 1 Übersicht 50:50 im Querformat, ab Buchungstabelle Hochkant */
  @page { size: A4 landscape; margin: 8mm; }
  @page portraitJournal { size: A4 portrait; margin: 10mm; }
  @media print {
    .builder, .no-print, .col-toggles { display:none !important; }
    body { background:#fff; padding:0; zoom:0.92; }
    .grid2 { display:grid !important; grid-template-columns:1fr 1fr !important; gap:12px !important; align-items:stretch !important; margin-bottom:0 !important; }
    .grid2 > div { display:flex !important; flex-direction:column !important; justify-content:space-between !important; }
    #cardChart { display:flex !important; flex-direction:column !important; }
    .chart { flex:1 !important; min-height:280px !important; align-items:flex-end !important; }
    .bars { height:240px !important; }
    .card { padding:10px !important; box-shadow:none !important; }
    .tbl-wrap { overflow:visible !important; }
    #cardJournal { page-break-before: always; break-before: page; page: portraitJournal; margin-top:10px; }
    #cardJournal table { min-width:0; font-size:10px; }
    tr { break-inside: avoid; page-break-inside: avoid; }
    .wrap { max-width: 100% !important; width: 100% !important; margin: 0 !important; }
    #cardJournal { page-break-before: always; break-before: page; page: portraitJournal; margin-top: 0; border: none !important; padding: 0 !important; }
  }
</style>

</head>
<body>
<div class="wrap">
  <div class="top">
    <div><h1>📊 __VEREIN__ – Finanzübersicht __YEAR__</h1><div style="font-size:12px;color:#cbd5e1;margin-top:3px;">Vorstands- &amp; Kassenprüfer-Ansicht (ohne Login) • Stand: __STAND__ Uhr</div></div>
    <button class="no-print" onclick="window.print()" style="background:#0f766e;color:#fff;border:none;padding:9px 14px;border-radius:6px;font-weight:700;cursor:pointer;">🖨️ Drucken / PDF</button>
  </div>
  <div class="builder no-print">
    <span style="font-size:12.5px;font-weight:700;color:#475569;">🧩 Ansicht:</span>
    <label><input type="checkbox" id="chkAccounts" checked onchange="render()"> Konten-Spiegel</label>
    <label><input type="checkbox" id="chkCategories" checked onchange="render()"> Kategorien</label>
    <label><input type="checkbox" id="chkChart" checked onchange="render()"> Diagramm</label>
    <label><input type="checkbox" id="chkIncludeDonations" checked onchange="render()"> Spenden einbeziehen</label>
    <label><input type="checkbox" id="chkIncludeTransfers" onchange="render()"> Umbuchungen einbeziehen</label>
    <label><input type="checkbox" id="chkJournal" checked onchange="render()"> Buchungen &amp; Belege</label>
  </div>
  <div class="grid2">
    <div style="display:flex;flex-direction:column;gap:14px;">
      <div class="card" id="cardAccounts"><h2>🏦 Konten-Spiegel (__YEAR__)</h2><div class="tbl-wrap"><table><thead><tr><th>Konto</th><th class="num">Anfang __YEAR__</th><th class="num">Ende __YEAR__</th><th class="num">Diff.</th></tr></thead><tbody id="tbAccounts"></tbody></table></div></div>
      <div class="card" id="cardCategories"><h2>📂 Kategorien &amp; Bereiche</h2><div class="tbl-wrap"><table><thead><tr><th>Kategorie / Bereich</th><th class="num">Ausgaben</th><th class="num">Einnahmen</th><th class="num">Saldo</th></tr></thead><tbody id="tbCategories"></tbody></table></div></div>
    </div>
    <div class="card" id="cardChart"><h2>📈 Jahres-Kennzahlen &amp; Vergleich</h2>
      <div class="kpis" id="kpiBox"></div>
      <div style="font-size:12px;margin-bottom:4px;"><span style="display:inline-block;width:11px;height:11px;background:#dc2626;border-radius:2px;"></span> Ausgaben &nbsp;&nbsp;<span style="display:inline-block;width:11px;height:11px;background:#10b981;border-radius:2px;"></span> Einnahmen</div>
      <div class="chart" id="chartBox"></div>
    </div>
  </div>
    <div class="card" id="cardJournal">
    <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:8px;margin-bottom:8px;">
      <div style="display:flex;align-items:center;flex-wrap:wrap;gap:10px;">
        <h2 style="border:none;margin:0;padding:0;">📑 Buchungen &amp; Belege (__YEAR__)</h2>
        <select id="selAccount" onchange="onAccountFilterChanged()" style="padding:5px 10px;border:1px solid #cbd5e1;border-radius:6px;font-size:12.5px;font-weight:700;background:#f8fafc;color:#0f172a;"></select>
      </div>
      <input type="text" id="txtFilter" class="search no-print" placeholder="🔍 Suchen (Empfänger, B0001, Zweck...)" oninput="renderJournal()"/>
    </div>
    <div class="col-toggles no-print">
      <span style="font-size:11.5px;color:#64748b;font-weight:600;">Spalten:</span>
      <button type="button" id="btnColAcc" data-col="c-acc" onclick="toggleCol(this)">Konto</button>
      <button type="button" class="active" data-col="c-purpose" onclick="toggleCol(this)">Zweck</button>
      <button type="button" class="active" data-col="c-cat" onclick="toggleCol(this)">Kategorie</button>
      <button type="button" class="active" data-col="c-beleg" onclick="toggleCol(this)">Belege</button>
    </div>
    <div class="tbl-wrap"><table><thead><tr><th class="c-nr" onclick="sortBy('nr')" style="cursor:pointer;">Nr.<span id="si-nr"></span></th><th class="c-date" onclick="sortBy('date')" style="cursor:pointer;">Datum<span id="si-date">▼</span></th><th class="c-acc" onclick="sortBy('account')" style="cursor:pointer;">Konto<span id="si-account"></span></th><th class="c-partner" onclick="sortBy('partner')" style="cursor:pointer;">Empfänger / Partner<span id="si-partner"></span></th><th class="c-purpose" onclick="sortBy('purpose')" style="cursor:pointer;">Verwendungszweck<span id="si-purpose"></span></th><th class="c-cat" onclick="sortBy('cat')" style="cursor:pointer;">Kategorie<span id="si-cat"></span></th><th class="num c-out" onclick="sortBy('out')" style="cursor:pointer;">Ausgaben<span id="si-out"></span></th><th class="num c-in" onclick="sortBy('in')" style="cursor:pointer;">Einnahmen<span id="si-in"></span></th><th class="num c-saldo" onclick="sortBy('saldo')" style="cursor:pointer;">Saldo<span id="si-saldo"></span></th><th class="c-beleg">Belege</th></tr></thead><tbody id="tbJournal"></tbody></table></div>
  </div>
    <div class="card no-print" id="cardAnalytics" style="margin-top:14px;">
    <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:8px;margin-bottom:10px;">
      <h2 style="border:none;margin:0;padding:0;">🔬 Interaktive Detail-Auswertung (__YEAR__)</h2>
      <div class="col-toggles" style="margin:0;">
        <button type="button" class="active" data-preset="dept_cat" onclick="setAnalyticsPreset(this,'dept_cat')">Bereich + Kategorie</button>
        <button type="button" data-preset="sphere" onclick="setAnalyticsPreset(this,'sphere')">Steuersphären</button>
        <button type="button" data-preset="dept" onclick="setAnalyticsPreset(this,'dept')">Bereiche</button>
        <button type="button" data-preset="month" onclick="setAnalyticsPreset(this,'month')">Monatsverlauf</button>
        <button type="button" data-preset="partner" onclick="setAnalyticsPreset(this,'partner')">Top-Partner</button>
      </div>
    </div>
    <div style="display:flex;flex-wrap:wrap;gap:8px;align-items:center;margin-bottom:10px;background:#f8fafc;padding:8px 10px;border-radius:8px;border:1px solid #e2e8f0;">
      <span style="font-size:12px;font-weight:700;color:#475569;">Gruppieren:</span>
      <select id="selGroupBy" onchange="renderAnalytics()" style="padding:4px 8px;border:1px solid #cbd5e1;border-radius:6px;font-size:12.5px;">
        <option value="dept_cat">Bereich → Kategorie</option>
        <option value="sphere_cat">Steuersphäre → Kategorie</option>
        <option value="sphere">Steuersphäre</option>
        <option value="dept">Bereich (Abteilung)</option>
        <option value="cat">Kategorie</option>
        <option value="month">Monat (Jan–Dez)</option>
        <option value="partner">Empfänger / Partner</option>
        <option value="account">Konto</option>
      </select>
      <span style="font-size:12px;font-weight:700;color:#475569;margin-left:6px;">Filter Sphäre:</span>
      <select id="selFilterSphere" onchange="renderAnalytics()" style="padding:4px 8px;border:1px solid #cbd5e1;border-radius:6px;font-size:12.5px;"><option value="">Alle Sphären</option></select>
      <span style="font-size:12px;font-weight:700;color:#475569;margin-left:6px;">Filter Bereich:</span>
      <select id="selFilterDept" onchange="renderAnalytics()" style="padding:4px 8px;border:1px solid #cbd5e1;border-radius:6px;font-size:12.5px;"><option value="">Alle Bereiche</option></select>
      <label style="font-size:12px;font-weight:600;margin-left:auto;cursor:pointer;"><input type="checkbox" id="chkAnaTransfers" onchange="renderAnalytics()"> Umbuchungen einbeziehen</label>
    </div>
    <div class="tbl-wrap"><table><thead><tr><th id="thAnaGroup">Gruppe</th><th class="num">Buchungen</th><th class="num">Ausgaben</th><th class="num">Einnahmen</th><th class="num">Saldo</th><th class="num">Anteil Ausg.</th></tr></thead><tbody id="tbAnalytics"></tbody></table></div>
    <div style="font-size:11.5px;color:#64748b;margin-top:6px;">💡 Tipp: Klicke auf eine Zeile, um oben im Buchungsjournal direkt nach diesem Begriff zu filtern.</div>
  </div>
  <div class="card no-print" id="cardAnalytics" style="margin-top:14px;">
    <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:8px;margin-bottom:10px;">
      <h2 style="border:none;margin:0;padding:0;">🔬 Interaktive Detail-Auswertung (__YEAR__)</h2>
      <div class="col-toggles" style="margin:0;">
        <button type="button" class="active" data-preset="dept_cat" onclick="setAnalyticsPreset(this,'dept_cat')">Bereich + Kategorie</button>
        <button type="button" data-preset="sphere" onclick="setAnalyticsPreset(this,'sphere')">Steuersphären</button>
        <button type="button" data-preset="dept" onclick="setAnalyticsPreset(this,'dept')">Bereiche</button>
        <button type="button" data-preset="month" onclick="setAnalyticsPreset(this,'month')">Monatsverlauf</button>
        <button type="button" data-preset="partner" onclick="setAnalyticsPreset(this,'partner')">Top-Partner</button>
      </div>
    </div>
    <div style="display:flex;flex-wrap:wrap;gap:8px;align-items:center;margin-bottom:10px;background:#f8fafc;padding:8px 10px;border-radius:8px;border:1px solid #e2e8f0;">
      <span style="font-size:12px;font-weight:700;color:#475569;">Gruppieren:</span>
      <select id="selGroupBy" onchange="renderAnalytics()" style="padding:4px 8px;border:1px solid #cbd5e1;border-radius:6px;font-size:12.5px;">
        <option value="dept_cat">Bereich → Kategorie</option>
        <option value="sphere_cat">Steuersphäre → Kategorie</option>
        <option value="sphere">Steuersphäre</option>
        <option value="dept">Bereich (Abteilung)</option>
        <option value="cat">Kategorie</option>
        <option value="month">Monat (Jan–Dez)</option>
        <option value="partner">Empfänger / Partner</option>
        <option value="account">Konto</option>
      </select>
      <span style="font-size:12px;font-weight:700;color:#475569;margin-left:6px;">Filter Sphäre:</span>
      <select id="selFilterSphere" onchange="renderAnalytics()" style="padding:4px 8px;border:1px solid #cbd5e1;border-radius:6px;font-size:12.5px;"><option value="">Alle Sphären</option></select>
      <span style="font-size:12px;font-weight:700;color:#475569;margin-left:6px;">Filter Bereich:</span>
      <select id="selFilterDept" onchange="renderAnalytics()" style="padding:4px 8px;border:1px solid #cbd5e1;border-radius:6px;font-size:12.5px;"><option value="">Alle Bereiche</option></select>
      <label style="font-size:12px;font-weight:600;margin-left:auto;cursor:pointer;"><input type="checkbox" id="chkAnaTransfers" onchange="renderAnalytics()"> Umbuchungen einbeziehen</label>
    </div>
    <div class="tbl-wrap"><table><thead><tr><th id="thAnaGroup">Gruppe</th><th class="num">Buchungen</th><th class="num">Ausgaben</th><th class="num">Einnahmen</th><th class="num">Saldo</th><th class="num">Anteil Ausg.</th></tr></thead><tbody id="tbAnalytics"></tbody></table></div>
    <div style="font-size:11.5px;color:#64748b;margin-top:6px;">💡 Tipp: Klicke auf eine Zeile, um oben im Buchungsjournal direkt nach diesem Begriff zu filtern.</div>
  </div>

</div>
<script>
const DATA = __JSON__;
const fmt = v => v.toLocaleString('de-DE', {minimumFractionDigits:2, maximumFractionDigits:2}) + ' €';
const hiddenCols = new Set(['c-acc']);
let sortKey = 'date', sortDir = -1;
function sortBy(k) {
  sortDir = (sortKey === k) ? -sortDir : ((k==='date'||k==='nr'||k==='out'||k==='in'||k==='saldo') ? -1 : 1);
  sortKey = k;
  ['nr','date','account','partner','purpose','cat','out','in','saldo'].forEach(id => { const el=document.getElementById('si-'+id); if(el) el.textContent = (id===k ? (sortDir===1?'▲':'▼') : ''); });
  renderJournal();
}

function initAccountDropdown() {
  const sel = document.getElementById('selAccount');
  const opts = DATA.accounts.map(a => `<option value="${a.name}">${a.name}</option>`).join('');
  sel.innerHTML = opts + `<option value="__ALL__">Alle Konten anzeigen</option>`;
  if (DATA.accounts.length === 0) { sel.value = '__ALL__'; hiddenCols.delete('c-acc'); document.getElementById('btnColAcc').classList.add('active'); }
}
function onAccountFilterChanged() {
  const isAll = document.getElementById('selAccount').value === '__ALL__';
  const btn = document.getElementById('btnColAcc');
  if (isAll) { hiddenCols.delete('c-acc'); btn.classList.add('active'); }
  else { hiddenCols.add('c-acc'); btn.classList.remove('active'); }
  renderJournal();
}
function toggleCol(btn) { const cls = btn.getAttribute('data-col'); hiddenCols.has(cls) ? (hiddenCols.delete(cls), btn.classList.add('active')) : (hiddenCols.add(cls), btn.classList.remove('active')); applyColVisibility(); }
function applyColVisibility() { ['c-acc','c-purpose','c-cat','c-beleg'].forEach(cls => { const show = !hiddenCols.has(cls); document.querySelectorAll('.' + cls).forEach(el => el.style.display = show ? '' : 'none'); }); }
function render() {
  const showAcc = document.getElementById('chkAccounts').checked, showCat = document.getElementById('chkCategories').checked, showChart = document.getElementById('chkChart').checked, showJrn = document.getElementById('chkJournal').checked;
  const incDon = document.getElementById('chkIncludeDonations').checked, incTrf = document.getElementById('chkIncludeTransfers').checked;
  const isIncluded = c => (!c.isDonation || incDon) && (!c.isTransfer || incTrf);
  document.getElementById('cardAccounts').style.display = showAcc ? '' : 'none'; document.getElementById('cardCategories').style.display = showCat ? '' : 'none'; document.getElementById('cardChart').style.display = showChart ? '' : 'none'; document.getElementById('cardJournal').style.display = showJrn ? '' : 'none';
  const totalDiff = DATA.sumEnd - DATA.sumStart;
  document.getElementById('tbAccounts').innerHTML = DATA.accounts.map(a => `<tr><td>${a.name}</td><td class="num">${fmt(a.start)}</td><td class="num">${fmt(a.end)}</td><td class="num ${a.diff>=0?'pos':'neg'}">${fmt(a.diff)}</td></tr>`).join('') + `<tr class="sumrow"><td>Gesamt</td><td class="num">${fmt(DATA.sumStart)}</td><td class="num">${fmt(DATA.sumEnd)}</td><td class="num ${totalDiff>=0?'pos':'neg'}">${fmt(totalDiff)}</td></tr>`;
  document.getElementById('kpiBox').innerHTML = `<div class="kpi"><div class="lbl">Anfangsbestand ${DATA.year}</div><div class="val">${fmt(DATA.sumStart)}</div></div><div class="kpi"><div class="lbl">Endbestand ${DATA.year}</div><div class="val">${fmt(DATA.sumEnd)}</div></div><div class="kpi"><div class="lbl">Jahres-Saldo ${DATA.year}</div><div class="val ${totalDiff>=0?'pos':'neg'}">${fmt(totalDiff)}</div></div>`;
  let sumOut = 0, sumIn = 0; const activeCats = DATA.categories.filter(isIncluded);
  const fmtShort = v => v.toLocaleString('de-DE', {maximumFractionDigits:0}) + ' €';
  const niceCeil = v => { if (v <= 0) return 100; const e = Math.pow(10, Math.floor(Math.log10(v))), f = v / e; return (f<=1?1:f<=2?2:f<=2.5?2.5:f<=4?4:f<=5?5:f<=8?8:10) * e; };
  const catRows = DATA.categories.map(c => { if (isIncluded(c)) { sumOut += c.ausgaben; sumIn += c.einnahmen; } const cls = c.isUncat ? 'uncat' : (c.isDonation||c.isTransfer) ? 'special' : ''; return `<tr class="${cls}"><td>${c.isUncat ? '⚠️ ' + c.name : c.name}</td><td class="num neg">${fmt(c.ausgaben)}</td><td class="num pos">${fmt(c.einnahmen)}</td><td class="num ${c.saldo>=0?'pos':'neg'}">${fmt(c.saldo)}</td></tr>`; }).join('');
  const excluded = [...(!incDon ? ['Spenden'] : []), ...(!incTrf ? ['int. Buchungen'] : [])];
  document.getElementById('tbCategories').innerHTML = catRows + `<tr class="sumrow"><td>${excluded.length ? 'Gesamt (ohne ' + excluded.join(' & ') + ')' : 'Gesamt (alle Buchungen)'}</td><td class="num neg">${fmt(sumOut)}</td><td class="num pos">${fmt(sumIn)}</td><td class="num ${(sumIn-sumOut)>=0?'pos':'neg'}">${fmt(sumIn-sumOut)}</td></tr>`;
  const scaleMax = niceCeil(Math.max(1, ...activeCats.flatMap(c => [c.ausgaben, c.einnahmen])));
  const gridHtml = [0, 0.25, 0.5, 0.75, 1].map(t => `<div class="grid-line" style="bottom:${t*100}%;${t===0?'border-top:none;':''}"><span class="grid-lbl">${fmtShort(scaleMax*t)}</span></div>`).join('');
  const colsHtml = activeCats.map(c => `<div class="bar-col" title="${c.name}&#10;Ausgaben: ${fmt(c.ausgaben)}&#10;Einnahmen: ${fmt(c.einnahmen)}"><div class="bars"><div class="bar out" style="height:${((c.ausgaben/scaleMax)*100).toFixed(1)}%"></div><div class="bar in" style="height:${((c.einnahmen/scaleMax)*100).toFixed(1)}%"></div></div></div>`).join('');
  const xLabelsHtml = activeCats.map(c => `<div class="x-lbl-slot"><span class="x-lbl-text">${c.name}</span></div>`).join('');
  document.getElementById('chartBox').innerHTML = `<div class="chart-stage">${gridHtml}<div class="chart-cols">${colsHtml}</div></div><div class="chart-x-labels">${xLabelsHtml}</div>`;

  renderJournal();
}
function renderJournal() {
  const q = (document.getElementById('txtFilter').value || '').toLowerCase();
  const selAcc = document.getElementById('selAccount').value;
  const rows = DATA.journal.filter(r => (selAcc === '__ALL__' || r.account === selAcc) && (!q || `#${String(r.nr).padStart(3,'0')} ${r.date} ${r.account} ${r.partner} ${r.purpose} ${r.cat} ${r.dept} ${r.invNo||''} ${(r.belege||[]).map(b=>b.belegId+' '+b.fileName).join(' ')}`.toLowerCase().includes(q)));
  rows.sort((a,b) => {
    const val = r => sortKey==='date' ? r.date.split('.').reverse().join('') : sortKey==='out' ? (r.amount<0?-r.amount:-1) : sortKey==='in' ? (r.amount>0?r.amount:-1) : (r[sortKey]??'');
    const va = val(a), vb = val(b);
    return va < vb ? -sortDir : va > vb ? sortDir : (b.nr - a.nr);
  });

  document.getElementById('tbJournal').innerHTML = rows.map(r => {
    const links = (r.belege && r.belege.length) ? r.belege.map(b => {
            if (b.path) {
        return `<a class="beleg-badge" href="${encodeURI(b.path)}" target="_blank" title="${b.fileName}"><span class="beleg-id" style="margin-right:0;">${b.belegId || b.fileName}</span></a>`;
      }
      if (b.path) {
        return `<a class="beleg-badge" href="${encodeURI(b.path)}" target="_blank" title="${b.fileName}"><span class="beleg-id" style="margin-right:0;">${b.belegId || b.fileName}</span></a>`;
      }
      return `<span class="beleg-badge" style="cursor:default;"><span class="beleg-id" style="margin-right:0;">${b.belegId || 'Beleg'}</span></span>`;
    }).join(' ') : '—';
    const inv = r.invNo ? `<div style="font-size:11px;color:#64748b;">Re-Nr.: ${r.invNo}</div>` : '';
    const outStr = r.amount < 0 ? fmt(Math.abs(r.amount)) : '';
    const inStr = r.amount > 0 ? fmt(r.amount) : '';
        const hasNotes = r.notes && r.notes.trim().length > 0;
        const purposeHtml = hasNotes
      ? `<div style="font-weight:600;color:#0f172a;">${r.notes}</div>${(r.purpose && r.purpose.trim() !== r.notes.trim()) ? `<div style="font-size:10px;font-style:italic;color:#94a3b8;margin-top:2px;line-height:1.25;">Bank: ${r.purpose}</div>` : ''}`
      : `<div style="color:#475569;">${r.purpose || ''}</div>`;
    const catHtml = r.cat ? r.cat : `<span style="color:#b45309;font-style:italic;">Nicht kategorisiert</span>`;
    return `<tr><td class="c-nr" style="color:#64748b;font-family:Consolas,monospace;">#${String(r.nr).padStart(3,'0')}</td><td class="c-date">${r.date}</td><td class="c-acc">${r.account}</td><td class="c-partner">${r.partner}</td><td class="c-purpose">${purposeHtml}${inv}</td><td class="c-cat">${catHtml}</td><td class="num c-out neg">${outStr}</td><td class="num c-in pos">${inStr}</td><td class="num c-saldo" style="font-weight:700;color:#0f172a;">${fmt(r.saldo)}</td><td class="c-beleg">${links}</td></tr>`;
  }).join('');
  applyColVisibility();
}

function initAnalyticsFilters() {
  const spheres = [...new Set(DATA.journal.map(r => r.sphere).filter(Boolean))].sort();
  const depts = [...new Set(DATA.journal.map(r => r.dept).filter(Boolean))].sort();
  document.getElementById('selFilterSphere').innerHTML = `<option value="">Alle Sphären</option>` + spheres.map(s => `<option value="${s}">${s}</option>`).join('');
  document.getElementById('selFilterDept').innerHTML = `<option value="">Alle Bereiche</option>` + depts.map(d => `<option value="${d}">${d}</option>`).join('');
}
function setAnalyticsPreset(btn, mode) {
  document.querySelectorAll('#cardAnalytics [data-preset]').forEach(b => b.classList.remove('active'));
  btn.classList.add('active');
  document.getElementById('selGroupBy').value = mode;
  renderAnalytics();
}
function filterJournalByTerm(term) {
  if (!term || term.startsWith('(') || term.startsWith('20')) return;
  const inp = document.getElementById('txtFilter');
  inp.value = term;
  renderJournal();
  document.getElementById('cardJournal').scrollIntoView({ behavior: 'smooth' });
}
function renderAnalytics() {
  const mode = document.getElementById('selGroupBy').value;
  const fSphere = document.getElementById('selFilterSphere').value;
  const fDept = document.getElementById('selFilterDept').value;
  const incTrf = document.getElementById('chkAnaTransfers').checked;
  const months = ['01 Jan','02 Feb','03 Mär','04 Apr','05 Mai','06 Jun','07 Jul','08 Aug','09 Sep','10 Okt','11 Nov','12 Dez'];

  const filtered = DATA.journal.filter(r => {
    const isTrf = (r.sphere || '').toLowerCase().includes('geldtransfer') || (r.sphere || '').toLowerCase().includes('umbuchung');
    if (!incTrf && isTrf) return false;
    if (fSphere && r.sphere !== fSphere) return false;
    if (fDept && r.dept !== fDept) return false;
    return true;
  });

  const map = new Map();
  filtered.forEach(r => {
    const d = r.dept || '(Ohne Bereich)', c = r.cat || '(Nicht kategorisiert)', s = r.sphere || '(Ohne Sphäre)';
    const mIdx = parseInt((r.date || '01.01').split('.')[1], 10) - 1;
    const key = mode === 'dept_cat' ? `${d} → ${c}`
              : mode === 'sphere_cat' ? `${s} → ${c}`
              : mode === 'sphere' ? s
              : mode === 'dept' ? d
              : mode === 'cat' ? c
              : mode === 'month' ? (months[mIdx] || 'Unbekannt')
              : mode === 'partner' ? (r.partner || '(Ohne Partner)')
              : (r.account || '(Ohne Konto)');
    const searchKey = mode === 'dept_cat' ? (r.cat || r.dept) : mode === 'sphere_cat' ? (r.cat || r.sphere) : key;
    if (!map.has(key)) map.set(key, { key, searchKey, count: 0, out: 0, inc: 0 });
    const g = map.get(key);
    g.count++;
    if (r.amount < 0) g.out += Math.abs(r.amount); else g.inc += r.amount;
  });

  const list = [...map.values()].sort((a, b) => mode === 'month' ? a.key.localeCompare(b.key) : (b.out + b.inc) - (a.out + a.inc));
  const totOut = list.reduce((s, x) => s + x.out, 0), totInc = list.reduce((s, x) => s + x.inc, 0), totCnt = list.reduce((s, x) => s + x.count, 0);
  document.getElementById('tbAnalytics').innerHTML = list.map(g => {
    const sal = g.inc - g.out, pct = totOut > 0 ? ((g.out / totOut) * 100).toFixed(1) + ' %' : '—';
    return `<tr style="cursor:pointer;" onclick="filterJournalByTerm('${g.searchKey.replace(/'/g, "\\'")}')"><td><strong>${g.key}</strong></td><td class="num">${g.count}</td><td class="num neg">${fmt(g.out)}</td><td class="num pos">${fmt(g.inc)}</td><td class="num ${sal>=0?'pos':'neg'}">${fmt(sal)}</td><td class="num" style="color:#64748b;">${pct}</td></tr>`;
  }).join('') + `<tr class="sumrow"><td>Gesamt (Auswahl)</td><td class="num">${totCnt}</td><td class="num neg">${fmt(totOut)}</td><td class="num pos">${fmt(totInc)}</td><td class="num ${(totInc-totOut)>=0?'pos':'neg'}">${fmt(totInc-totOut)}</td><td class="num">100 %</td></tr>`;
}

initAccountDropdown();
initAnalyticsFilters();
renderAnalytics();
render();
</script>
</body>
</html>
""";
}
