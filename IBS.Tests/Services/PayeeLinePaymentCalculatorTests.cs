using IBS.Models.Filpride.AccountsPayable;
using IBS.Services;

namespace IBS.Tests.Services
{
    public class PayeeLinePaymentCalculatorTests
    {
        [Fact]
        public void ApplyPayment_FullPayment_SettlesEveryLine()
        {
            var lines = CreateLines((100m, 0m), (50m, 0m));

            var shares = PayeeLinePaymentCalculator.ApplyPayment(lines, 150m);

            Assert.Equal([100m, 50m], shares);
            Assert.Equal([100m, 50m], lines.Select(line => line.AmountPaid));
        }

        [Fact]
        public void ApplyPayment_PartialPayments_AddUpWithoutExceedingAnyLine()
        {
            var lines = CreateLines((33.3333m, 0m), (33.3333m, 0m), (0.0001m, 0m));

            var shares = PayeeLinePaymentCalculator.ApplyPayment(lines, 10m);
            Assert.Equal(10m, shares.Sum());

            PayeeLinePaymentCalculator.ApplyPayment(lines, 56.6667m);
            Assert.All(lines, line => Assert.Equal(line.Amount, line.AmountPaid));
        }

        [Fact]
        public void ReversePayment_KeepsWhatOtherPaymentsCovered()
        {
            var lines = CreateLines((100m, 0m), (50m, 0m));
            PayeeLinePaymentCalculator.ApplyPayment(lines, 90m);
            PayeeLinePaymentCalculator.ApplyPayment(lines, 60m);

            PayeeLinePaymentCalculator.ReversePayment(lines, 90m);

            Assert.Equal([40m, 20m], lines.Select(line => line.AmountPaid));
        }

        [Fact]
        public void ReversePayment_StaleLineBalance_DoesNotGoNegative()
        {
            var lines = CreateLines((100m, 20m), (0m, 0m));

            PayeeLinePaymentCalculator.ReversePayment(lines, 60m);

            Assert.Equal([0m, 0m], lines.Select(line => line.AmountPaid));
        }

        private static List<FilprideCheckVoucherDetail> CreateLines(params (decimal Amount, decimal AmountPaid)[] lines)
        {
            return lines
                .Select(line => new FilprideCheckVoucherDetail { Amount = line.Amount, AmountPaid = line.AmountPaid })
                .ToList();
        }
    }
}
