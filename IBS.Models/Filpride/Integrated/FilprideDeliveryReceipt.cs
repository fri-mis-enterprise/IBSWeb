using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using IBS.Models.Enums;
using IBS.Models.Filpride.AccountsPayable;
using IBS.Models.Filpride.MasterFile;

namespace IBS.Models.Filpride.Integrated
{
    public class FilprideDeliveryReceipt : BaseEntity
    {
        [Key]
        [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
        public int DeliveryReceiptId { get; set; }

        [StringLength(13)]
        [Display(Name = "DR No")]
        public string DeliveryReceiptNo { get; set; } = null!;

        [Column(TypeName = "date")]
        [DisplayFormat(DataFormatString = "{0:MMM dd, yyyy}")]
        public DateOnly Date { get; set; }

        [Column(TypeName = "date")]
        [DisplayFormat(DataFormatString = "{0:MMM dd, yyyy}")]
        public DateOnly? DeliveredDate { get; set; }

        #region--Customer properties

        public int CustomerId { get; set; }

        [ForeignKey(nameof(CustomerId))]
        public FilprideCustomer? Customer { get; set; }

        [StringLength(200)]
        public string CustomerAddress { get; set; } = null!;

        [StringLength(20)]
        public string CustomerTin { get; set; } = null!;

        #endregion

        #region--COS properties

        public int CustomerOrderSlipId { get; set; }

        [ForeignKey(nameof(CustomerOrderSlipId))]
        public FilprideCustomerOrderSlip? CustomerOrderSlip { get; set; }

        #endregion

        [StringLength(1000)]
        public string Remarks
        {
            get => _remarks;
            set => _remarks = value.Trim();
        }

        private string _remarks = null!;

        [Column(TypeName = "numeric(18,4)")]
        [DisplayFormat(DataFormatString = "{0:#,##0.0000;(#,##0.0000)}", ApplyFormatInEditMode = false)]
        public decimal Quantity { get; set; }

        [Column(TypeName = "numeric(18,4)")]
        [DisplayFormat(DataFormatString = "{0:#,##0.0000;(#,##0.0000)}", ApplyFormatInEditMode = false)]
        public decimal TotalAmount { get; set; }

        public bool IsPrinted { get; set; }

        [StringLength(50)]
        public string ManualDrNo
        {
            get => _manualDrNo;
            set => _manualDrNo = value.Trim();
        }

        private string _manualDrNo = null!;

        [StringLength(50)]
        public string Status { get; set; } = nameof(DRStatus.PendingDelivery);

        #region Appointing Hauler

        public int? HaulerId { get; set; }

        [ForeignKey(nameof(HaulerId))]
        public FilprideSupplier? Hauler { get; set; }

        [StringLength(200)]
        public string? Driver { get; set; }

        [StringLength(200)]
        public string? PlateNo
        {
            get => _plateNo;
            set => _plateNo = value?.Trim();
        }

        private string? _plateNo;

        [Column(TypeName = "numeric(18,4)")]
        [DisplayFormat(DataFormatString = "{0:#,##0.0000;(#,##0.0000)}", ApplyFormatInEditMode = false)]
        public decimal Freight { get; set; }

        [Column(TypeName = "numeric(18,4)")]
        [DisplayFormat(DataFormatString = "{0:#,##0.0000;(#,##0.0000)}", ApplyFormatInEditMode = false)]
        public decimal ECC { get; set; }

        #endregion

        #region Booking of ATL

        [StringLength(20)]
        public string? AuthorityToLoadNo { get; set; }

        #endregion

        public bool HasAlreadyInvoiced { get; set; }

        public int? PurchaseOrderId { get; set; }

        [ForeignKey(nameof(PurchaseOrderId))]
        public FilpridePurchaseOrder? PurchaseOrder { get; set; }

        [Column(TypeName = "numeric(18,4)")]
        public decimal FreightAmount { get; set; }

        public int? CommissioneeId { get; set; }

        [ForeignKey(nameof(CommissioneeId))]
        public FilprideSupplier? Commissionee { get; set; }

        [Column(TypeName = "numeric(18,4)")]
        public decimal CommissionRate { get; set; }

        [Column(TypeName = "numeric(18,4)")]
        public decimal CommissionAmountPaid { get; set; }

        [Column(TypeName = "numeric(18,4)")]
        public decimal FreightAmountPaid { get; set; }

        public bool IsCommissionPaid { get; set; }

        public bool IsFreightPaid { get; set; }

        [Column(TypeName = "numeric(18,4)")]
        public decimal CommissionAmount { get; set; }

        public bool HasReceivingReport { get; set; }

        [StringLength(200)]
        public string? HaulerName { get; set; }

        [StringLength(20)]
        public string? HaulerVatType { get; set; }

        [StringLength(20)]
        public string? HaulerTaxType { get; set; }

        [Column(TypeName = "varchar(15)")]
        public string? HaulerDocumentType { get; set; }

        public int AuthorityToLoadId { get; set; }

        [ForeignKey(nameof(AuthorityToLoadId))]
        public FilprideAuthorityToLoad? AuthorityToLoad { get; set; }

        [Column(TypeName = "varchar(15)")]
        public string Type { get; set; } = string.Empty;

        public ICollection<FilprideDeliveryReceiptDetail> Details { get; set; } = new List<FilprideDeliveryReceiptDetail>();

        [Column(TypeName = "numeric(18,4)")]
        public decimal CwtPercent { get; set; }

        [Column(TypeName = "numeric(18,4)")]
        public decimal CwvPercent { get; set; }

        [StringLength(20)]
        public string CustomerVatType { get; set; } = string.Empty;

        public bool HasEwt { get; set; }

        public bool HasWvat { get; set; }

        [StringLength(200)]
        public string? HaulerInvoiceNo { get; set; }

        [Column(TypeName = "date")]
        public DateOnly? HaulerInvoiceDate { get; set; }

        [Column(TypeName = "numeric(18,4)")]
        public decimal HaulerInvoiceAmount { get; set; }

        // Maps to PostgreSQL xmin so concurrent payments fail instead of overwriting paid amounts.
        [Timestamp]
        public uint Version { get; set; }
    }
}
