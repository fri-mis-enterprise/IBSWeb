using IBS.Services;

namespace IBS.Tests.Services
{
    public class TradeVoucherDisplayCalculatorTests
    {
        private const string _onePercentEwtAccount = "201030210";

        [Fact]
        public void Calculate_FullPayment_ReturnsFullBaseVatAndWithholding()
        {
            var (baseAmount, inputVat, withholding) = TradeVoucherDisplayCalculator.Calculate(
                [(112m, true, true, 0.01m, 111m)]);

            Assert.Equal(100m, baseAmount);
            Assert.Equal(12m, inputVat);
            Assert.Equal(1m, withholding[_onePercentEwtAccount]);
        }

        [Fact]
        public void Calculate_PartialPayment_ProratesByNetPayable()
        {
            var (baseAmount, inputVat, withholding) = TradeVoucherDisplayCalculator.Calculate(
                [(112m, true, true, 0.01m, 55.5m)]);

            Assert.Equal(50m, baseAmount);
            Assert.Equal(6m, inputVat);
            Assert.Equal(0.5m, withholding[_onePercentEwtAccount]);
        }

        [Fact]
        public void Calculate_NonVatableNonTaxable_ReturnsGrossWithNoVatOrWithholding()
        {
            var (baseAmount, inputVat, withholding) = TradeVoucherDisplayCalculator.Calculate(
                [(100m, false, false, 0.01m, 100m)]);

            Assert.Equal(100m, baseAmount);
            Assert.Equal(0m, inputVat);
            Assert.Empty(withholding);
        }

        [Fact]
        public void Calculate_MultipleDocuments_SumsWithholdingPerAccount()
        {
            var (baseAmount, inputVat, withholding) = TradeVoucherDisplayCalculator.Calculate(
                [(112m, true, true, 0.01m, 111m), (224m, true, true, 0.01m, 222m)]);

            Assert.Equal(300m, baseAmount);
            Assert.Equal(36m, inputVat);
            Assert.Equal(3m, withholding[_onePercentEwtAccount]);
        }

        [Theory]
        [InlineData(112, 0.01, 111.0001)]
        [InlineData(112, 0.03, 100)]
        [InlineData(112, 0.01, 50.00001)]
        [InlineData(112, 0.01, 0)]
        [InlineData(0, 0.01, 10)]
        public void Calculate_InvalidInput_Throws(decimal gross, decimal taxPercent, decimal payment)
        {
            Assert.Throws<ArgumentException>(() => TradeVoucherDisplayCalculator.Calculate(
                [(gross, true, true, taxPercent, payment)]));
        }
    }
}
