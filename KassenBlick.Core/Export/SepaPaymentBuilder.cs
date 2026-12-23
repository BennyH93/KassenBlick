using System;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Xml.Linq;

namespace KassenBlick.Core.Export;

public static class SepaPaymentBuilder
{
    public static string NormalizeIban(string? raw) =>
        new((raw ?? "").Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());

    public static bool HasPlausibleIban(string? raw)
    {
        string iban = NormalizeIban(raw);
        return iban.Length is >= 15 and <= 34 && char.IsLetter(iban[0]) && char.IsLetter(iban[1]);
    }

    /// <summary>Erzeugt den UTF-8-Payload nach EPC069-12 für GiroCode-QR-Codes.</summary>
    public static string BuildEpcPayload(string recipient, string iban, decimal amount, string reference, string bic = "")
    {
        string cleanIban = NormalizeIban(iban);
        string cleanName = Truncate(recipient.Trim(), 70);
        string cleanRef = Truncate(reference.Trim(), 140);
        string amt = amount > 0 ? $"EUR{amount.ToString("0.00", CultureInfo.InvariantCulture)}" : "";

        // Feste 11-Zeilen-Struktur nach EPC069-12 (Version 002, UTF-8 = 1, SCT)
        return string.Join("\n", new[]
        {
            "BCD",
            "002",
            "1",
            "SCT",
            bic.Trim().ToUpperInvariant(),
            cleanName,
            cleanIban,
            amt,
            "",
            "",
            cleanRef
        });
    }

    /// <summary>Erzeugt eine einzelne SEPA-Überweisung als pain.001.001.03-XML.</summary>
    public static string BuildSinglePain001Xml(
        string debtorName,
        string debtorIban,
        string creditorName,
        string creditorIban,
        decimal amount,
        string remittanceInfo,
        DateTime? executionDate = null)
    {
        XNamespace ns = "urn:iso:std:iso:20022:tech:xsd:pain.001.001.03";
        string msgId = $"KB-{DateTime.UtcNow:yyyyMMddHHmmss}";
        string execDate = (executionDate ?? DateTime.Today).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        string amtStr = Math.Abs(amount).ToString("0.00", CultureInfo.InvariantCulture);

        var doc = new XDocument(
            new XDeclaration("1.0", "UTF-8", null),
            new XElement(ns + "Document",
                new XElement(ns + "CstmrCdtTrfInitn",
                    new XElement(ns + "GrpHdr",
                        new XElement(ns + "MsgId", msgId),
                        new XElement(ns + "CreDtTm", DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture)),
                        new XElement(ns + "NbOfTxs", "1"),
                        new XElement(ns + "CtrlSum", amtStr),
                        new XElement(ns + "InitgPty",
                            new XElement(ns + "Nm", Truncate(debtorName.Trim(), 70)))),
                    new XElement(ns + "PmtInf",
                        new XElement(ns + "PmtInfId", msgId + "-1"),
                        new XElement(ns + "PmtMtd", "TRF"),
                        new XElement(ns + "NbOfTxs", "1"),
                        new XElement(ns + "CtrlSum", amtStr),
                        new XElement(ns + "PmtTpInf",
                            new XElement(ns + "SvcLvl",
                                new XElement(ns + "Cd", "SEPA"))),
                        new XElement(ns + "ReqdExctnDt", execDate),
                        new XElement(ns + "Dbtr",
                            new XElement(ns + "Nm", Truncate(debtorName.Trim(), 70))),
                        new XElement(ns + "DbtrAcct",
                            new XElement(ns + "Id",
                                new XElement(ns + "IBAN", NormalizeIban(debtorIban)))),
                        new XElement(ns + "ChrgBr", "SLEV"),
                        new XElement(ns + "CdtTrfTxInf",
                            new XElement(ns + "PmtId",
                                new XElement(ns + "EndToEndId", "NOTPROVIDED")),
                            new XElement(ns + "Amt",
                                new XElement(ns + "InstdAmt", new XAttribute("Ccy", "EUR"), amtStr)),
                            new XElement(ns + "Cdtr",
                                new XElement(ns + "Nm", Truncate(creditorName.Trim(), 70))),
                            new XElement(ns + "CdtrAcct",
                                new XElement(ns + "Id",
                                    new XElement(ns + "IBAN", NormalizeIban(creditorIban)))),
                            new XElement(ns + "RmtInf",
                                new XElement(ns + "Ustrd", Truncate(remittanceInfo.Trim(), 140))))))));

        return doc.ToString();
    }

    private static string Truncate(string value, int maxLen) =>
        value.Length <= maxLen ? value : value[..maxLen];
}
