using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json;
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

        var groupMap = new Dictionary<string, (decimal Out, decimal In, bool IsTransfer, bool IsDonation)>(StringComparer.OrdinalIgnoreCase);
        foreach (var tx in yearTransactions)
        {
            bool isTransfer = tx.Sphere.StartsWith("Geldtransfer", StringComparison.OrdinalIgnoreCase);
            bool isDonation = tx.CategoryName.Contains("Spende", StringComparison.OrdinalIgnoreCase) && !tx.CategoryName.Contains("Blutspende", StringComparison.OrdinalIgnoreCase);
            string label = isTransfer ? "Interne Umbuchungen"
                         : isDonation ? "Spenden"
                         : !string.IsNullOrWhiteSpace(tx.CategoryName) ? tx.CategoryName
                         : !string.IsNullOrWhiteSpace(tx.Department) ? tx.Department
                         : "Sonstiges / Unbekannt";

            if (!groupMap.TryGetValue(label, out var cur)) cur = (0m, 0m, isTransfer, isDonation);
            if (tx.Amount < 0) cur.Out += Math.Abs(tx.Amount);
            else cur.In += tx.Amount;
            groupMap[label] = cur;
        }

        var categoryRows = groupMap
            .Select(kv => new { name = kv.Key, ausgaben = kv.Value.Out, einnahmen = kv.Value.In, saldo = kv.Value.In - kv.Value.Out, isTransfer = kv.Value.IsTransfer, isDonation = kv.Value.IsDonation })
            .OrderBy(r => r.isTransfer || r.isDonation).ThenBy(r => r.name).ToList();

        var accNames = accounts.ToDictionary(a => a.Id, a => a.DisplayName);
        var journalRows = yearTransactions.Select(tx => new
        {
            date = tx.BookingDate.ToString("dd.MM.yyyy"),
            account = accNames.TryGetValue(tx.BankAccountId, out var n) ? n : "",
            partner = tx.PartnerName,
            purpose = tx.Purpose,
            dept = tx.Department,
            cat = tx.CategoryName,
            amount = tx.Amount,
            files = txBelegLinks.TryGetValue(tx.Id, out var f) ? f : new List<string>()
        }).ToList();

        string jsonData = JsonSerializer.Serialize(new
        {
            verein = vereinName,
            year,
            stand = DateTime.Now.ToString("dd.MM.yyyy HH:mm", de),
            sumStart,
            sumEnd,
            accounts = accountRows,
            categories = categoryRows,
            journal = journalRows
        });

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
<title>Kassenbericht __VEREIN__ – __YEAR__</title>
<style>
  body { font-family:'Segoe UI',system-ui,sans-serif; background:#f1f5f9; color:#0f172a; margin:0; padding:20px; }
  .wrap { max-width:1380px; margin:0 auto; }
  .top { background:#1e293b; color:#fff; padding:18px 22px; border-radius:10px; display:flex; justify-content:space-between; align-items:center; flex-wrap:wrap; gap:12px; }
  .top h1 { margin:0; font-size:20px; }
  .builder { background:#fff; border:1px solid #cbd5e1; border-radius:10px; padding:12px 16px; margin:14px 0; display:flex; flex-wrap:wrap; gap:14px; align-items:center; }
  .builder label { display:flex; align-items:center; gap:6px; font-size:13px; font-weight:600; cursor:pointer; background:#f8fafc; padding:5px 10px; border-radius:6px; border:1px solid #e2e8f0; }
  .grid2 { display:grid; grid-template-columns:1.15fr 1fr; gap:16px; margin-bottom:16px; }
  @media(max-width:1050px){ .grid2 { grid-template-columns:1fr; } }
  .card { background:#fff; border:1px solid #e2e8f0; border-radius:10px; padding:16px; box-shadow:0 1px 2px rgba(0,0,0,.04); }
  .card h2 { margin:0 0 12px 0; font-size:15px; border-bottom:1px solid #e2e8f0; padding-bottom:6px; }
  table { width:100%; border-collapse:collapse; font-size:13px; }
  th, td { padding:7px 8px; border-bottom:1px solid #f1f5f9; text-align:left; }
  th { background:#f8fafc; font-weight:700; color:#334155; }
  .num { text-align:right; font-variant-numeric:tabular-nums; white-space:nowrap; }
  .pos { color:#059669; font-weight:600; }
  .neg { color:#dc2626; font-weight:600; }
  .sumrow td { font-weight:700; background:#ecfdf5; border-top:2px solid #10b981; }
  .special td { background:#f8fafc; font-style:italic; }
  .kpis { display:grid; grid-template-columns:repeat(3,1fr); gap:10px; margin-bottom:14px; }
  .kpi { background:#f8fafc; border:1px solid #e2e8f0; border-radius:8px; padding:10px 12px; }
  .kpi .lbl { font-size:11.5px; color:#64748b; font-weight:600; }
  .kpi .val { font-size:17px; font-weight:800; margin-top:2px; }
  .chart { display:flex; align-items:flex-end; gap:10px; height:290px; padding:24px 8px 6px 8px; border-bottom:2px solid #cbd5e1; overflow-x:auto; }
  .bar-grp { display:flex; flex-direction:column; align-items:center; min-width:56px; flex:1; }
  .bars { display:flex; align-items:flex-end; gap:4px; height:230px; }
  .bar { width:16px; border-radius:4px 4px 0 0; }
  .bar.out { background:#dc2626; }
  .bar.in { background:#10b981; }
  .bar-lbl { font-size:11px; text-align:center; margin-top:6px; color:#334155; max-width:74px; word-wrap:break-word; }
  .search { width:320px; max-width:100%; padding:7px 10px; border:1px solid #cbd5e1; border-radius:6px; font-size:13px; }
  a.beleg { display:inline-block; background:#e0f2fe; color:#0369a1; padding:2px 7px; border-radius:4px; text-decoration:none; font-size:11.5px; font-weight:600; margin:1px 2px; }
  @media print { .builder, .no-print { display:none !important; } body { background:#fff; padding:0; } }
</style>
</head>
<body>
<div class="wrap">
  <div class="top">
    <div>
      <h1>📊 __VEREIN__ – Finanzübersicht __YEAR__</h1>
      <div style="font-size:12.5px;color:#cbd5e1;margin-top:3px;">Vorstands- &amp; Kassenprüfer-Ansicht (ohne Login) • Stand: __STAND__ Uhr</div>
    </div>
    <button class="no-print" onclick="window.print()" style="background:#0f766e;color:#fff;border:none;padding:9px 14px;border-radius:6px;font-weight:700;cursor:pointer;">🖨️ Drucken / PDF</button>
  </div>
  <div class="builder no-print">
    <span style="font-size:13px;font-weight:700;color:#475569;">🧩 Ansicht anpassen:</span>
    <label><input type="checkbox" id="chkAccounts" checked onchange="render()"> Konten-Spiegel</label>
    <label><input type="checkbox" id="chkCategories" checked onchange="render()"> Kategorien-Tabelle</label>
    <label><input type="checkbox" id="chkChart" checked onchange="render()"> Diagramm</label>
    <label><input type="checkbox" id="chkIncludeDonations" onchange="render()"> Spenden einbeziehen</label>
    <label><input type="checkbox" id="chkIncludeTransfers" onchange="render()"> Interne Umbuchungen einbeziehen</label>
    <label><input type="checkbox" id="chkJournal" checked onchange="render()"> Buchungen &amp; Belege</label>
  </div>
  <div class="grid2">
    <div style="display:flex;flex-direction:column;gap:16px;">
      <div class="card" id="cardAccounts"><h2>🏦 Konten-Spiegel (__YEAR__)</h2>
        <table><thead><tr><th>Konto</th><th class="num">Anfang __YEAR__</th><th class="num">Ende __YEAR__</th><th class="num">Veränderung</th></tr></thead><tbody id="tbAccounts"></tbody></table>
      </div>
      <div class="card" id="cardCategories"><h2>📂 Kategorien &amp; Bereiche</h2>
        <table><thead><tr><th>Kategorie / Bereich</th><th class="num">Ausgaben</th><th class="num">Einnahmen</th><th class="num">Saldo</th></tr></thead><tbody id="tbCategories"></tbody></table>
      </div>
    </div>
    <div class="card" id="cardChart"><h2>📈 Jahres-Kennzahlen &amp; Vergleich</h2>
      <div class="kpis" id="kpiBox"></div>
      <div style="font-size:12px;margin-bottom:4px;"><span style="display:inline-block;width:11px;height:11px;background:#dc2626;border-radius:2px;"></span> Ausgaben &nbsp;&nbsp;<span style="display:inline-block;width:11px;height:11px;background:#10b981;border-radius:2px;"></span> Einnahmen</div>
      <div class="chart" id="chartBox"></div>
    </div>
  </div>
  <div class="card" id="cardJournal">
    <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:8px;margin-bottom:10px;">
      <h2 style="border:none;margin:0;padding:0;">📑 Buchungen &amp; Belege (__YEAR__)</h2>
      <input type="text" id="txtFilter" class="search no-print" placeholder="🔍 Suchen..." oninput="renderJournal()"/>
    </div>
    <table><thead><tr><th>Datum</th><th>Konto</th><th>Empfänger / Partner</th><th>Verwendungszweck</th><th>Kategorie</th><th class="num">Betrag</th><th>Belege</th></tr></thead><tbody id="tbJournal"></tbody></table>
  </div>
</div>
<script>
const DATA = __JSON__;
const fmt = v => v.toLocaleString('de-DE', {minimumFractionDigits:2, maximumFractionDigits:2}) + ' €';

function render() {
  const showAcc = document.getElementById('chkAccounts').checked;
  const showCat = document.getElementById('chkCategories').checked;
  const showChart = document.getElementById('chkChart').checked;
  const incDon = document.getElementById('chkIncludeDonations').checked;
  const incTrf = document.getElementById('chkIncludeTransfers').checked;
  const isIncluded = c => (!c.isDonation || incDon) && (!c.isTransfer || incTrf);

  const showJrn = document.getElementById('chkJournal').checked;

  document.getElementById('cardAccounts').style.display = showAcc ? '' : 'none';
  document.getElementById('cardCategories').style.display = showCat ? '' : 'none';
  document.getElementById('cardChart').style.display = showChart ? '' : 'none';
  document.getElementById('cardJournal').style.display = showJrn ? '' : 'none';

  let accHtml = '';
  DATA.accounts.forEach(a => {
    accHtml += `<tr><td>${a.name}</td><td class="num">${fmt(a.start)}</td><td class="num">${fmt(a.end)}</td><td class="num ${a.diff>=0?'pos':'neg'}">${fmt(a.diff)}</td></tr>`;
  });
  const totalDiff = DATA.sumEnd - DATA.sumStart;
  accHtml += `<tr class="sumrow"><td>Gesamtbestand</td><td class="num">${fmt(DATA.sumStart)}</td><td class="num">${fmt(DATA.sumEnd)}</td><td class="num ${totalDiff>=0?'pos':'neg'}">${fmt(totalDiff)}</td></tr>`;
  document.getElementById('tbAccounts').innerHTML = accHtml;

  document.getElementById('kpiBox').innerHTML = `
    <div class="kpi"><div class="lbl">Anfangsbestand ${DATA.year}</div><div class="val">${fmt(DATA.sumStart)}</div></div>
    <div class="kpi"><div class="lbl">Endbestand ${DATA.year}</div><div class="val">${fmt(DATA.sumEnd)}</div></div>
    <div class="kpi"><div class="lbl">Jahres-Saldo ${DATA.year}</div><div class="val ${totalDiff>=0?'pos':'neg'}">${fmt(totalDiff)}</div></div>`;

  let catHtml = '', sumOut = 0, sumIn = 0;
  const activeCats = DATA.categories.filter(c => isIncluded(c));
  DATA.categories.forEach(c => {
    if (isIncluded(c)) { sumOut += c.ausgaben; sumIn += c.einnahmen; }
    catHtml += `<tr class="${(c.isDonation||c.isTransfer)?'special':''}"><td>${c.name}</td><td class="num neg">${fmt(c.ausgaben)}</td><td class="num pos">${fmt(c.einnahmen)}</td><td class="num ${c.saldo>=0?'pos':'neg'}">${fmt(c.saldo)}</td></tr>`;
  });
  const netSaldo = sumIn - sumOut;
  const excluded = [...(!incDon ? ['Spenden'] : []), ...(!incTrf ? ['int. Buchungen'] : [])];
  const sumLabel = excluded.length ? `Gesamt (ohne ${excluded.join(' & ')})` : 'Gesamt (alle Buchungen)';
  catHtml += `<tr class="sumrow"><td>${sumLabel}</td><td class="num neg">${fmt(sumOut)}</td><td class="num pos">${fmt(sumIn)}</td><td class="num ${netSaldo>=0?'pos':'neg'}">${fmt(netSaldo)}</td></tr>`;
  document.getElementById('tbCategories').innerHTML = catHtml;

  const maxVal = Math.max(1, ...activeCats.flatMap(c => [c.ausgaben, c.einnahmen]));
  document.getElementById('chartBox').innerHTML = activeCats.map(c => {
    const hOut = Math.round((c.ausgaben / maxVal) * 215);
    const hIn = Math.round((c.einnahmen / maxVal) * 215);
    return `<div class="bar-grp" title="${c.name} | Ausgaben: ${fmt(c.ausgaben)} | Einnahmen: ${fmt(c.einnahmen)}">
      <div class="bars"><div class="bar out" style="height:${hOut}px"></div><div class="bar in" style="height:${hIn}px"></div></div>
      <div class="bar-lbl">${c.name}</div></div>`;
  }).join('');
  renderJournal();
}

function renderJournal() {
  const q = (document.getElementById('txtFilter').value || '').toLowerCase();
  const rows = DATA.journal.filter(r => !q || `${r.date} ${r.account} ${r.partner} ${r.purpose} ${r.cat} ${r.dept}`.toLowerCase().includes(q));
  document.getElementById('tbJournal').innerHTML = rows.map(r => {
    const links = r.files.length ? r.files.map(f => `<a class="beleg" href="${encodeURI(f)}" target="_blank">📄 ${f.split('/').pop()}</a>`).join('') : '—';
    return `<tr><td>${r.date}</td><td>${r.account}</td><td>${r.partner}</td><td>${r.purpose}</td><td>${r.cat}</td><td class="num ${r.amount>=0?'pos':'neg'}">${fmt(r.amount)}</td><td>${links}</td></tr>`;
  }).join('');
}
render();
</script>
</body>
</html>
""";
}