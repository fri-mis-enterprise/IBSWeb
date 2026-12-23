using IBS.Models.Enums;
using IBS.Models.Filpride.Books;
using IBS.Services;

namespace IBS.Tests.Services
{
    public class SubsidiaryLedgerCalculatorTests
    {
        [Fact]
        public void Calculate_CreditAccount_ReconcilesSubAccountsAndUnassignedEntriesToLedger()
        {
            var account = SubsidiaryLedgerCalculator.Calculate(
                [
                    CreateEntry(2, 0m, 50m, SubAccountType.Supplier, 1, "Alpha"),
                    CreateEntry(1, 30m, 0m, SubAccountType.Supplier, 1, "Alpha"),
                    CreateEntry(3, 0m, 7m)
                ],
                [
                    new(SubAccountType.Supplier, 1, "Alpha", -100m),
                    new(SubAccountType.Supplier, 2, "Beta", -40m),
                    new(SubAccountType.Supplier, 3, "Settled", 0m),
                    new(null, null, null, -5m)
                ],
                false);

            Assert.True(account.UsesSubAccounts);
            Assert.Equal(["Alpha", "Beta"], account.SubAccounts.Select(subAccount => subAccount.Name));
            Assert.Equal(100m, account.SubAccounts[0].BeginningBalance);
            Assert.Equal([70m, 120m], account.SubAccounts[0].Lines.Select(line => line.RunningBalance));
            Assert.Empty(account.SubAccounts[1].Lines);
            Assert.Equal(40m, account.SubAccounts[1].Totals.Balance);
            Assert.Equal(new(30m, 50m, 20m, 160m), account.SubAccountTotals);
            Assert.Equal(new(0m, 7m, 7m, 12m), account.UnassignedTotals);
            Assert.Equal(new(30m, 57m, 27m, 172m), account.LedgerTotals);
        }

        [Fact]
        public void Calculate_DebitAccount_IncreasesBalanceWithDebits()
        {
            var account = SubsidiaryLedgerCalculator.Calculate(
                [CreateEntry(1, 30m, 10m, SubAccountType.Customer, 1, "Alpha")],
                [new(SubAccountType.Customer, 1, "Alpha", 100m)],
                true);

            Assert.Equal(new(30m, 10m, 20m, 120m), account.LedgerTotals);
        }

        [Fact]
        public void Calculate_SameIdWithDifferentTypes_KeepsSubAccountsSeparate()
        {
            var account = SubsidiaryLedgerCalculator.Calculate(
                [
                    CreateEntry(1, 10m, 0m, SubAccountType.Customer, 1, "Customer"),
                    CreateEntry(2, 20m, 0m, SubAccountType.Supplier, 1, "Supplier")
                ],
                [],
                true);

            Assert.Equal([10m, 20m], account.SubAccounts.Select(subAccount => subAccount.Totals.Balance));
        }

        [Fact]
        public void Calculate_EntryWithIdButNoType_IsUnassigned()
        {
            var account = SubsidiaryLedgerCalculator.Calculate(
                [CreateEntry(1, 10m, 0m, null, 1, "Alpha")],
                [],
                true);

            Assert.False(account.UsesSubAccounts);
            Assert.Empty(account.SubAccounts);
            Assert.Equal(10m, account.UnassignedTotals.Balance);
        }

        private static FilprideGeneralLedgerBook CreateEntry(
            int id,
            decimal debit,
            decimal credit,
            SubAccountType? type = null,
            int? subAccountId = null,
            string? name = null)
        {
            return new FilprideGeneralLedgerBook
            {
                GeneralLedgerBookId = id,
                Date = new DateOnly(2026, 12, 1),
                Debit = debit,
                Credit = credit,
                SubAccountType = type,
                SubAccountId = subAccountId,
                SubAccountName = name
            };
        }
    }
}
