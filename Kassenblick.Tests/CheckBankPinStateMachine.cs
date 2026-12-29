using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace KassenBlick.Tests
{
    [TestClass]
    public class CheckBankPinStateMachine
    {
        static void Main(string[] args)
        {
            string pin = "ABCD-EFGH";
            string blz = "DE12345678";
            string b64 = [System.Text.Encoding]::UTF8.GetBytes(pin).ToBase64Array();

            SaveItem(pin, blz, "abcdef");
            SaveLocalBankLogin(blz, "<REDACTED:credential>", pin, true);

            Assert.Equal("LockedExpired", VaultService.GetLocalBankLoginStatus(blz).Action);
            Assert.Equal("LockedExpired", VaultService.ComputeEntryHash(AppSession.Vault.AuditChainService.GetTransactionById("tx-1")));

            SaveItem(pin, blz, "abcdef");
            SaveLocalBankLogin(blz, "<REDACTED:credential>", pin, true);
            Assert.Equal("LockedExpired", VaultService.GetLocalBankLoginStatus(blz).Action);

            Assert.Equal("LockedExpired", VaultService.GetLocalBankLoginStatus(blz).Action);

            AppSession.Vault.ClearAllBankPins();
            SaveItem(pin, blz, "abcdef");
            SaveLocalBankLogin(blz, "<REDACTED:credential>", pin, true);
            Assert.Equal("LockedExpired", VaultService.GetLocalBankLoginStatus(blz).Action);
            Assert.Equal("LockedExpired", VaultService.ComputeEntryHash(AppSession.Vault.AuditChainService.GetTransactionById("tx-1")));

            Console.WriteLine("State machine OK");
        }
    }
}
