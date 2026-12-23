using IBS.Models.Enums;
using IBS.Models.Filpride.Books;

namespace IBS.Services
{
    public static class SubsidiaryLedgerCalculator
    {
        public sealed record BeginningBalance(SubAccountType? Type, int? Id, string? Name, decimal NetDebit);

        public sealed record Totals(decimal Debit, decimal Credit, decimal MonthToDate, decimal Balance);

        public sealed record Line(FilprideGeneralLedgerBook Entry, decimal MonthToDate, decimal RunningBalance);

        public sealed record SubAccount(string? Name, decimal BeginningBalance, IReadOnlyList<Line> Lines, Totals Totals);

        public sealed record Account(
            bool UsesSubAccounts,
            IReadOnlyList<SubAccount> SubAccounts,
            Totals SubAccountTotals,
            Totals UnassignedTotals,
            Totals LedgerTotals);

        private sealed record SubAccountKey(SubAccountType? Type, int? Id);

        public static Account Calculate(
            IEnumerable<FilprideGeneralLedgerBook> entries,
            IEnumerable<BeginningBalance> beginningBalances,
            bool isDebitAccount)
        {
            var entriesByKey = entries.ToLookup(entry => GetKey(entry.SubAccountType, entry.SubAccountId));
            var beginningByKey = beginningBalances
                .GroupBy(balance => GetKey(balance.Type, balance.Id))
                .ToDictionary(
                    group => group.Key,
                    group => (group.First().Name, NetDebit: group.Sum(balance => balance.NetDebit)));

            // Sub-accounts without movement are still listed when they carry a balance, so totals match the general ledger.
            var subAccounts = entriesByKey
                .Select(group => group.Key)
                .Union(beginningByKey.Where(balance => balance.Value.NetDebit != 0m).Select(balance => balance.Key))
                .Where(key => key.Id.HasValue)
                .Select(key => CreateSubAccount(
                    entriesByKey[key].MaxBy(entry => entry.Date)?.SubAccountName ?? beginningByKey.GetValueOrDefault(key).Name,
                    entriesByKey[key],
                    beginningByKey.GetValueOrDefault(key).NetDebit,
                    isDebitAccount))
                .OrderBy(subAccount => subAccount.Name)
                .ToList();

            var unassignedKey = GetKey(null, null);
            var unassigned = CreateSubAccount(
                null,
                entriesByKey[unassignedKey],
                beginningByKey.GetValueOrDefault(unassignedKey).NetDebit,
                isDebitAccount);
            var subAccountTotals = Sum(subAccounts.Select(subAccount => subAccount.Totals));

            return new Account(
                entriesByKey.Any(group => group.Key.Id.HasValue) || beginningByKey.Keys.Any(key => key.Id.HasValue),
                subAccounts,
                subAccountTotals,
                unassigned.Totals,
                Sum([subAccountTotals, unassigned.Totals]));
        }

        public static Totals Sum(IEnumerable<Totals> totals)
        {
            return totals.Aggregate(
                new Totals(0m, 0m, 0m, 0m),
                (sum, item) => new Totals(
                    sum.Debit + item.Debit,
                    sum.Credit + item.Credit,
                    sum.MonthToDate + item.MonthToDate,
                    sum.Balance + item.Balance));
        }

        private static SubAccount CreateSubAccount(
            string? name,
            IEnumerable<FilprideGeneralLedgerBook> entries,
            decimal beginningNetDebit,
            bool isDebitAccount)
        {
            var beginningBalance = isDebitAccount ? beginningNetDebit : -beginningNetDebit;
            var lines = new List<Line>();
            var debit = 0m;
            var credit = 0m;
            var monthToDate = 0m;
            var runningBalance = beginningBalance;

            foreach (var entry in entries.OrderBy(entry => entry.Date).ThenBy(entry => entry.GeneralLedgerBookId))
            {
                var movement = isDebitAccount ? entry.Debit - entry.Credit : entry.Credit - entry.Debit;
                debit += entry.Debit;
                credit += entry.Credit;
                monthToDate += movement;
                runningBalance += movement;
                lines.Add(new Line(entry, monthToDate, runningBalance));
            }

            return new SubAccount(
                name,
                beginningBalance,
                lines,
                new Totals(debit, credit, monthToDate, runningBalance));
        }

        // An entry counts toward a sub-account only when both the type and the id are recorded.
        private static SubAccountKey GetKey(SubAccountType? type, int? id)
        {
            return type.HasValue && id.HasValue
                ? new SubAccountKey(type, id)
                : new SubAccountKey(null, null);
        }
    }
}
