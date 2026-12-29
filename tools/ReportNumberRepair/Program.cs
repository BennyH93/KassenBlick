using KassenBlick.Core.Database;
using System.Text;

string dbPath = args.Length > 0 ? args[0] : Prompt("DB-Pfad: ");
string password = args.Length > 1 ? args[1] : PromptPassword("Master-Passwort: ");

if (!File.Exists(dbPath))
{
    Console.WriteLine("DB nicht gefunden.");
    return 1;
}

string backup = $"{dbPath}.bak-{DateTime.Now:yyyyMMddHHmmss}";
File.Copy(dbPath, backup);
Console.WriteLine($"Backup: {backup}");

using var db = new KasseDbContext(dbPath, password);
db.InitializeSchema();
var repo = new KasseRepository(db);

int total = 0, broken = 0;
foreach (var acc in repo.GetAllBankAccountsIncludingInactive())
{
    var list = repo.SearchTransactions(acc.Id, null);
    foreach (var group in list.GroupBy(t => t.BookingDate.Year))
    {
        var ordered = group.OrderBy(t => t.BookingDate).ThenBy(t => t.CreatedAt).ThenBy(t => t.Id, StringComparer.Ordinal).ToList();
        using var conn = db.CreateOpenConnection();
        using var tx = conn.BeginTransaction();
        int n = 1;
        foreach (var t in ordered)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE Transactions SET ReportNumber = $n WHERE Id = $id;";
            cmd.Parameters.AddWithValue("$n", n);
            cmd.Parameters.AddWithValue("$id", t.Id);
            cmd.ExecuteNonQuery();
            n++;
        }
        tx.Commit();
        total += ordered.Count;
    }

    var check = repo.SearchTransactions(acc.Id, null);
    foreach (var group in check.GroupBy(t => t.BookingDate.Year))
    {
        var nums = group.Select(t => t.ReportNumber).OrderBy(n => n).ToList();
        if (nums.Count == 0 || nums.First() != 1 || nums.Last() != nums.Count || nums.Distinct().Count() != nums.Count)
            broken++;
    }
    Console.WriteLine($"{acc.DisplayName}: {list.Count} Belege neu nummeriert");
}

Console.WriteLine(broken == 0 ? $"OK: {total} Belege, jede Konto+Jahr-Reihe lückenlos ab 1." : $"FEHLER: {broken} Reihe(n) nicht lückenlos.");
return broken == 0 ? 0 : 1;

static string Prompt(string text)
{
    Console.Write(text);
    return Console.ReadLine() ?? "";
}

static string PromptPassword(string text)
{
    Console.Write(text);
    var sb = new StringBuilder();
    while (true)
    {
        var key = Console.ReadKey(intercept: true);
        if (key.Key == ConsoleKey.Enter) break;
        if (key.Key == ConsoleKey.Backspace) { if (sb.Length > 0) sb.Length--; }
        else { sb.Append(key.KeyChar); Console.Write("*"); }
    }
    Console.WriteLine();
    return sb.ToString();
}