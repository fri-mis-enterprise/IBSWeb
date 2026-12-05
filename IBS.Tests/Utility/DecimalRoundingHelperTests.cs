using IBS.Utility.Helpers;

namespace IBS.Tests.Utility
{
    public class DecimalRoundingHelperTests
    {
        [Theory]
        [InlineData(1.23455, 1.2346)]
        [InlineData(-1.23455, -1.2346)]
        [InlineData(1.23454, 1.2345)]
        public void RoundToFour_RoundsMidpointAwayFromZero(decimal value, decimal expected)
        {
            Assert.Equal(expected, DecimalRoundingHelper.RoundToFour(value));
        }

        [Theory]
        [InlineData(10, 0, 0)]
        [InlineData(10, 3, 3.3333)]
        public void DivideOrZero_ReturnsZeroForZeroDivisorAndRoundsOtherwise(decimal dividend, decimal divisor, decimal expected)
        {
            Assert.Equal(expected, DecimalRoundingHelper.DivideOrZero(dividend, divisor));
        }

        [Fact]
        public void ComputeAmountFromUnitPrice_RoundsUnitPriceBeforeMultiplying()
        {
            Assert.Equal(3.7038m, DecimalRoundingHelper.ComputeAmountFromUnitPrice(3m, 1.23456m));
        }

        [Theory]
        [InlineData(true, 100)]
        [InlineData(false, 112)]
        public void ComputeVatAwareAmountFromUnitPrice_RemovesVatOnlyWhenVatable(bool isVatable, decimal expected)
        {
            Assert.Equal(expected, DecimalRoundingHelper.ComputeVatAwareAmountFromUnitPrice(10m, 11.2m, isVatable));
        }

        [Theory]
        [InlineData(0, 0)]
        [InlineData(112, 100)]
        [InlineData(100, 89.2857)]
        public void ComputeNetOfVat_DividesByOnePointOneTwo(decimal gross, decimal expected)
        {
            Assert.Equal(expected, DecimalRoundingHelper.ComputeNetOfVat(gross));
        }

        [Fact]
        public void NetOfVatPlusVat_ReturnsTheGrossAmount()
        {
            var net = DecimalRoundingHelper.ComputeNetOfVat(100m);
            var vat = DecimalRoundingHelper.ComputeVatAmount(net);

            Assert.Equal(10.7143m, vat);
            Assert.Equal(100m, net + vat);
        }

        [Theory]
        [InlineData(100, 0.01, 1)]
        [InlineData(100, 0, 0)]
        [InlineData(0, 0.01, 0)]
        [InlineData(89.2857, 0.005, 0.4464)]
        public void ComputeEwtAmount_AppliesPercentToNetOfVat(decimal netOfVat, decimal percent, decimal expected)
        {
            Assert.Equal(expected, DecimalRoundingHelper.ComputeEwtAmount(netOfVat, percent));
        }

        [Theory]
        [InlineData(112, 0, 0)]
        [InlineData(112, 4, 25)]
        public void ComputeNetUnitValue_ReturnsNetOfVatPerUnit(decimal gross, decimal quantity, decimal expected)
        {
            Assert.Equal(expected, DecimalRoundingHelper.ComputeNetUnitValue(gross, quantity));
        }
    }
}
