using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using MimeKit;

namespace KassenBlick.UI;

public static class EmailToPdfConverter
{
    public static async Task<string> ConvertEmlToCleanPdfAsync(string emlFilePath)
    {
        var message = MimeMessage.Load(emlFilePath);

        string from = message.From.ToString();
        string to = message.To.ToString();
        string date = message.Date.ToLocalTime().ToString("dd.MM.yyyy HH:mm") + " Uhr";
        string subject = string.IsNullOrWhiteSpace(message.Subject) ? "(Kein Betreff)" : message.Subject;

        var attachmentNames = message.Attachments
            .OfType<MimePart>()
            .Select(a => a.FileName)
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .ToList();

        string bodyHtml;
        if (!string.IsNullOrWhiteSpace(message.HtmlBody))
        {
            bodyHtml = message.HtmlBody;
        }
        else
        {
            string plain = WebUtility.HtmlEncode(message.TextBody ?? "");
            bodyHtml = $"<div style=\"white-space: pre-wrap; overflow-wrap: anywhere; word-break: break-word;\">{plain}</div>";
        }

        string attBanner = attachmentNames.Count > 0
            ? $"<div class=\"att-info\"><strong>Enthaltene Anhänge der Original-E-Mail (separat abgelegt):</strong> {WebUtility.HtmlEncode(string.Join(", ", attachmentNames))}</div>"
            : "";

        string fullHtml = $@"<!DOCTYPE html>
<html lang=""de"">
<head>
<meta charset=""utf-8""/>
<style>
  @page {{ size: A4 portrait; margin: 16mm; }}
  body {{
    font-family: 'Segoe UI', Arial, sans-serif;
    font-size: 11pt;
    line-height: 1.45;
    color: #0F172A;
    margin: 0;
    padding: 0;
    overflow-wrap: anywhere;
    word-wrap: break-word;
  }}
  .header-box {{
    background-color: #F8FAFC;
    border: 1px solid #CBD5E1;
    border-radius: 6px;
    padding: 12px 14px;
    margin-bottom: 14px;
  }}
  .subject {{
    font-size: 13.5pt;
    font-weight: bold;
    color: #002D55;
    margin-bottom: 8px;
    overflow-wrap: anywhere;
  }}
  table.meta {{
    width: 100%;
    border-collapse: collapse;
    font-size: 9.5pt;
    color: #334155;
  }}
  table.meta td {{
    padding: 2px 0;
    vertical-align: top;
  }}
  table.meta td.lbl {{
    width: 85px;
    font-weight: bold;
    color: #475569;
  }}
  .att-info {{
    background-color: #EBF5FF;
    border: 1px solid #B4C3D7;
    border-radius: 5px;
    padding: 7px 10px;
    font-size: 9pt;
    color: #002D55;
    margin-bottom: 14px;
  }}
  .mail-body {{
    max-width: 100%;
    overflow-wrap: anywhere;
    word-break: break-word;
  }}
  .mail-body img {{
    max-width: 100% !important;
    height: auto !important;
  }}
  .mail-body table {{
    max-width: 100% !important;
  }}
</style>
</head>
<body>
  <div class=""header-box"">
    <div class=""subject"">{WebUtility.HtmlEncode(subject)}</div>
    <table class=""meta"">
      <tr><td class=""lbl"">Von:</td><td>{WebUtility.HtmlEncode(from)}</td></tr>
      <tr><td class=""lbl"">An:</td><td>{WebUtility.HtmlEncode(to)}</td></tr>
      <tr><td class=""lbl"">Datum:</td><td>{WebUtility.HtmlEncode(date)}</td></tr>
    </table>
  </div>
  {attBanner}
  <div class=""mail-body"">{bodyHtml}</div>
</body>
</html>";

        string safeBaseName = string.Join("_", subject.Split(Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries)).Trim();
        if (string.IsNullOrWhiteSpace(safeBaseName)) safeBaseName = "EMail_Freigabe";
        if (safeBaseName.Length > 45) safeBaseName = safeBaseName[..45].Trim();

        string tempDir = Path.Combine(Path.GetTempPath(), "KassenBlick_MailPdf");
        Directory.CreateDirectory(tempDir);
        string outPdfPath = Path.Combine(tempDir, $"{Guid.NewGuid():N}_{safeBaseName}.pdf");

        string userDataFolder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "KassenBlick", "WebView2Cache");
        var env = await CoreWebView2Environment.CreateAsync(null, userDataFolder);

        var webView = new WebView2();
        var tcs = new TaskCompletionSource<bool>();

        await webView.EnsureCoreWebView2Async(env);
        webView.CoreWebView2.NavigationCompleted += (_, args) => tcs.TrySetResult(args.IsSuccess);
        webView.NavigateToString(fullHtml);
        await tcs.Task;

        var printSettings = webView.CoreWebView2.Environment.CreatePrintSettings();
        printSettings.ShouldPrintBackgrounds = true;
        printSettings.ShouldPrintHeaderAndFooter = false;
        printSettings.Orientation = CoreWebView2PrintOrientation.Portrait;

        bool ok = await webView.CoreWebView2.PrintToPdfAsync(outPdfPath, printSettings);
        webView.Dispose();

        if (!ok || !File.Exists(outPdfPath))
            throw new InvalidOperationException("Die E-Mail konnte nicht als PDF gerendert werden.");

        return outPdfPath;
    }
}
