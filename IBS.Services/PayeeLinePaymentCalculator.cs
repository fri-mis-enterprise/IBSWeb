using IBS.Models.Filpride.AccountsPayable;
using IBS.Utility.Helpers;

namespace IBS.Services
{
    public static class PayeeLinePaymentCalculator
    {
        // Proportional, because the payment form scales its journal entries by ratio and both must agree per account.
        public static decimal[] ApplyPayment(IReadOnlyList<FilprideCheckVoucherDetail> payeeLines, decimal amount)
        {
            var shares = Split(amount, payeeLines.Select(line => Math.Max(0m, line.Amount - line.AmountPaid)).ToArray());
            for (var i = 0; i < shares.Length; i++)
            {
                payeeLines[i].AmountPaid += shares[i];
            }

            return shares;
        }

        public static void ReversePayment(IReadOnlyList<FilprideCheckVoucherDetail> payeeLines, decimal amount)
        {
            var paidAmounts = payeeLines.Select(line => Math.Max(0m, line.AmountPaid)).ToArray();
            var shares = Split(Math.Min(amount, paidAmounts.Sum()), paidAmounts);
            for (var i = 0; i < shares.Length; i++)
            {
                payeeLines[i].AmountPaid = paidAmounts[i] - shares[i];
            }
        }

        private static decimal[] Split(decimal amount, decimal[] weights)
        {
            var shares = new decimal[weights.Length];
            var remainingWeight = weights.Sum();
            for (var i = 0; i < weights.Length; i++)
            {
                shares[i] = remainingWeight == 0m
                    ? amount
                    : DecimalRoundingHelper.RoundToFour(amount * weights[i] / remainingWeight);
                amount -= shares[i];
                remainingWeight -= weights[i];
            }

            return shares;
        }
    }
}
