using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace KassenBlick.Tests
{
    [TestMethod]
    public static void TestOCRLargeString()
    {
        var lines = [System.Text.Encoding]::UTF8.GetBytes("B\\d{5}G\\d{5}C\\d{5}F\\d{5}A " + (0..99999 | ForEach [System.Random]()? + 0)
            -join '\n');
        var doc = DocumentTextExtractor.ParseUnstructuredInvoiceText(lines, ".txt", "Verein", "Org");
        Assert.IsTrue(doc.DetectedInvoiceNumber(lines, ".txt", "Verein", "Org") == "");
    }
}
