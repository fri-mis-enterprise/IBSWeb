using Microsoft.AspNetCore.Mvc.Rendering;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace IBS.Models.Filpride.ViewModels
{
    public class ViewModelBook
    {
        [Display(Name = "Date From")]
        public DateOnly DateFrom { get; set; }

        [Display(Name = "Date To")]
        public DateOnly DateTo { get; set; }

        #region Filtering

        public List<SelectListItem>? SI { get; set; }

        public List<SelectListItem>? SOA { get; set; }

        public List<SelectListItem>? PO { get; set; }

        public List<int>? Customers { get; set; }
        public List<int>? Commissionee { get; set; }

        #region Gross Margin

        public List<SelectListItem>? CustomerList { get; set; }

        public List<SelectListItem>? CommissioneeList { get; set; }

        #endregion

        #region Purchase Report

        // New property for date selection type
        [Display(Name = "Date Selection Based On")]
        public string DateSelectionType { get; set; } = "RRDate";

        #endregion

        #region Liquidation Report

        public List<SelectListItem>? SupplierList { get; set; }

        public int? PurchaseOrderId { get; set; }

        public DateOnly? Period { get; set; }

        #endregion

        #region Accounts Payable Report

        [Display(Name = "Status Filter")]
        public string StatusFilter { get; set; } = "ValidOnly";

        #endregion

        #region Accounts Receivable Report

        [Display(Name = "Date Filter Based On")]
        public string CollectionDateSelectionType { get; set; } = "CollectionDate";

        [Display(Name = "Invoices Dated From")]
        public DateOnly? InvoicesFrom { get; set; }

        [Display(Name = "Customer")]
        public int? CustomerId { get; set; }

        #endregion

        #endregion
    }
}
