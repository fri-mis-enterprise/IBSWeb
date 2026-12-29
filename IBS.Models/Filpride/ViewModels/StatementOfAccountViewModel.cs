using IBS.Models.Filpride.MasterFile;

namespace IBS.Models.Filpride.ViewModels
{
    public class StatementOfAccountViewModel
    {
        public FilprideCustomer Customer { get; set; } = null!;

        public DateOnly AsOf { get; set; }

        public DateOnly? InvoicesFrom { get; set; }

        public string PreparedBy { get; set; } = string.Empty;

        public List<OpenReceivableViewModel> Invoices { get; set; } = [];
    }
}
