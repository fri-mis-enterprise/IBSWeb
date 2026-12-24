namespace IBS.Models.Filpride.ViewModels
{
    public class OpenReceivableViewModel
    {
        public DateOnly AsOf { get; set; }

        public string CustomerName { get; set; } = string.Empty;

        public string CustomerType { get; set; } = string.Empty;

        public string Terms { get; set; } = string.Empty;

        public bool IsWithholding { get; set; }

        public string VatType { get; set; } = string.Empty;

        public decimal EwtPercent { get; set; }

        public decimal RetentionRate { get; set; }

        public DateOnly InvoiceDate { get; set; }

        public DateOnly DueDate { get; set; }

        public string InvoiceNo { get; set; } = string.Empty;

        public string? DeliveryReceiptNo { get; set; }

        public decimal Amount { get; set; }

        public decimal Discount { get; set; }

        /// <summary>
        /// Debit memos less credit memos.
        /// </summary>
        public decimal MemoAmount { get; set; }

        public decimal AmountPaid { get; set; }

        public decimal Adjustments => MemoAmount - Discount;

        public decimal Balance => Amount + Adjustments - AmountPaid;

        public int DaysOverdue => Math.Max(0, AsOf.DayNumber - DueDate.DayNumber);

        public decimal Current => DaysOverdue == 0 ? Balance : 0m;

        public decimal OneToThirtyDays => DaysOverdue is >= 1 and <= 30 ? Balance : 0m;

        public decimal ThirtyOneToSixtyDays => DaysOverdue is >= 31 and <= 60 ? Balance : 0m;

        public decimal SixtyOneToNinetyDays => DaysOverdue is >= 61 and <= 90 ? Balance : 0m;

        public decimal OverNinetyDays => DaysOverdue > 90 ? Balance : 0m;
    }
}
