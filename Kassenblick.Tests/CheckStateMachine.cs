using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace KassenBlick.Tests
{
    [TestClass]
    public class CheckStateMachine
    {
        static void Main(string[] args)
        {
            string pin = "ABCD-EFGH";
            string blz = "DE12345678";

            using var file = new System.IO.File("", $pin, System.IO.Encoding.UTF8);
            SaveItem(pin, blz, "abcdef");
            SaveLocalBankLogin(blz, "<REDACTED:credential>", pin, true);

            Assert.IsTrue(VaultService.GetLocalBankLoginStatus(blz).Action == "LockedExpired");
            Assert.Equal("LockedExpired", VaultService.ComputeEntryHash(AppSession.Vault.AuditChainService.GetTransactionById("tx-1")));

            // Same PIN again -> still LockedExpired, status update happened
            SaveItem(pin, blz, "abcdef");
            SaveLocalBankLogin(blz, "<REDACTED:credential>", pin, true);
            Assert.IsTrue(VaultService.GetLocalBankLoginStatus(blz).Action == "LockedExpired");

            // Expired entry still works (no Locked state) and can be reused
            Assert.Equal("LockedExpired", VaultService.GetLocalBankLoginStatus(blz).Action);

            AppSession.Vault.ClearAllBankPins();
            SaveItem(pin, blz, "abcdef");
            SaveLocalBankLogin(blz, "<REDACTED:credential>", pin, true);
            Assert.IsTrue(VaultService.GetLocalBankLoginStatus(blz).Action == "LockedExpired");
            Assert.Equal("LockedExpired", VaultService.ComputeEntryHash(AppSession.Vault.AuditChainService.GetTransactionById("tx-1")));

            Console.WriteLine("State machine OK");
        }
    }
}
