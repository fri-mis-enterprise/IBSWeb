using IBS.Utility.Constants;
using IBS.Utility.Helpers;

namespace IBS.Tests.Utility
{
    public class HaulingChargeTests
    {
        [Fact]
        public void ChangingToExempt_AtSameGross_RemovesVatAndEwt()
        {
            var documented = new HaulingCharge(112m, SD.VatType_Vatable, SD.TaxType_WithTax, 0.02m);
            var undocumented = new HaulingCharge(112m, SD.VatType_Exempt, SD.TaxType_Exempt, 0.02m);

            Assert.Equal((100m, 12m, 2m, 110m), Split(documented));
            Assert.Equal((112m, 0m, 0m, 112m), Split(undocumented));
            Assert.NotEqual(documented, undocumented);
        }

        [Theory]
        [InlineData("112.0005")]
        [InlineData("0.007")]
        public void Split_AlwaysAddsBackToGross(string grossAmount)
        {
            var charge = new HaulingCharge(decimal.Parse(grossAmount, System.Globalization.CultureInfo.InvariantCulture),
                SD.VatType_Vatable, SD.TaxType_WithTax, 0.02m);

            Assert.Equal(charge.GrossAmount, charge.NetOfVatAmount + charge.VatAmount);
            Assert.Equal(charge.GrossAmount, charge.NetOfEwtAmount + charge.EwtAmount);
        }

        private static (decimal NetOfVat, decimal Vat, decimal Ewt, decimal NetOfEwt) Split(HaulingCharge charge) =>
            (charge.NetOfVatAmount, charge.VatAmount, charge.EwtAmount, charge.NetOfEwtAmount);
    }
}
