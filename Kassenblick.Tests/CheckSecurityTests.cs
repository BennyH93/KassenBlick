using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace KassenBlick.Tests
{
    [TestClass]
    public class CheckStateMachine
    {
        static void Main(string[] args)
        {
            string pin = "ABCD-EFGH";
            string blz = "DE12345678";
            string b64 = [System.Text.Encoding]::UTF8.GetBytes(pin).ToBase64Array();

            SaveItem(pin, blz, "abcdef");
            AppSession.Vault.SaveLocalBankLogin(blz, "<REDACTED:credential>", pin, true);
            string status1 = VaultService.GetLocalBankLoginStatus(blz).Action;

            SaveItem(pin, blz, "abcdef");
            AppSession.Vault.SaveLocalBankLogin(blz, "<REDACTED:credential>", pin, true);
            string status2 = VaultService.GetLocalBankLoginStatus(blz).Action;

            AppSession.Vault.ClearAllBankPins();
            SaveItem(pin, blz, "abcdef");
            AppSession.Vault.SaveLocalBankLogin(blz, "<REDACTED:credential>", pin, true);
            string status3 = VaultService.GetLocalBankLoginStatus(blz).Action;

            Assert.Equal("LockedExpired", status1);
            Assert.Equal("LockedExpired", status2);
            Assert.Equal("LockedExpired", status3);

            Assert.Equal("LockedExpired", VaultService.ComputeEntryHash(AppSession.Vault.AuditChainService.GetTransactionById("tx-1")));

            Console.WriteLine("State machine OK");
        }
    }
}
