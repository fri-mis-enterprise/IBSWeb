using IBS.Models.Filpride.ViewModels;

namespace IBS.Tests.Models
{
    public class OpenReceivableViewModelTests
    {
        private static readonly DateOnly _asOf = new(2026, 12, 24);

        [Theory]
        [InlineData(-5, 0, "Current")]
        [InlineData(0, 0, "Current")]
        [InlineData(1, 1, "1-30")]
        [InlineData(30, 30, "1-30")]
        [InlineData(31, 31, "31-60")]
        [InlineData(60, 60, "31-60")]
        [InlineData(61, 61, "61-90")]
        [InlineData(90, 90, "61-90")]
        [InlineData(91, 91, "Over 90")]
        public void Balance_FallsInOneAgeGroup(int daysPastDue, int expectedDaysOverdue, string expectedGroup)
        {
            var invoice = new OpenReceivableViewModel
            {
                AsOf = _asOf,
                DueDate = _asOf.AddDays(-daysPastDue),
                Amount = 100m
            };

            Assert.Equal(expectedDaysOverdue, invoice.DaysOverdue);
            Assert.Equal(expectedGroup == "Current" ? 100m : 0m, invoice.Current);
            Assert.Equal(expectedGroup == "1-30" ? 100m : 0m, invoice.OneToThirtyDays);
            Assert.Equal(expectedGroup == "31-60" ? 100m : 0m, invoice.ThirtyOneToSixtyDays);
            Assert.Equal(expectedGroup == "61-90" ? 100m : 0m, invoice.SixtyOneToNinetyDays);
            Assert.Equal(expectedGroup == "Over 90" ? 100m : 0m, invoice.OverNinetyDays);
        }

        [Fact]
        public void Balance_AppliesDiscountMemosAndPayments()
        {
            var invoice = new OpenReceivableViewModel
            {
                AsOf = _asOf,
                DueDate = _asOf.AddDays(-10),
                Amount = 1000m,
                Discount = 50m,
                MemoAmount = -100m,
                AmountPaid = 400m
            };

            Assert.Equal(-150m, invoice.Adjustments);
            Assert.Equal(450m, invoice.Balance);
            Assert.Equal(450m, invoice.OneToThirtyDays);
        }
    }
}
