using IBS.Utility.Constants;

namespace IBS.Utility.Helpers
{
    public sealed record HaulingCharge(decimal GrossAmount, string? VatType, string? TaxType, decimal EwtPercent)
    {
        public decimal NetOfVatAmount => VatType == SD.VatType_Vatable
            ? DecimalRoundingHelper.ComputeNetOfVat(GrossAmount)
            : GrossAmount;

        public decimal VatAmount => GrossAmount - NetOfVatAmount;

        public decimal EwtAmount => TaxType == SD.TaxType_WithTax
            ? DecimalRoundingHelper.ComputeEwtAmount(NetOfVatAmount, EwtPercent)
            : 0m;

        public decimal NetOfEwtAmount => DecimalRoundingHelper.ComputeNetOfEwt(GrossAmount, EwtAmount);
    }
}
