using IBS.DataAccess.Data;
using IBS.DataAccess.Repository.Filpride.IRepository;
using IBS.Models.Filpride.AccountsPayable;
using IBS.Models.Filpride.AccountsReceivable;
using IBS.Models.Filpride.Books;
using IBS.Models.Filpride.Integrated;
using IBS.Models.Enums;
using IBS.Models.Filpride.ViewModels;
using IBS.Utility.Constants;
using Microsoft.EntityFrameworkCore;

namespace IBS.DataAccess.Repository.Filpride
{
    public class ReportRepository : Repository<FilprideGeneralLedgerBook>, IReportRepository
    {
        private readonly ApplicationDbContext _db;

        public ReportRepository(ApplicationDbContext db) : base(db)
        {
            _db = db;
        }

        public async Task<List<FilprideGeneralLedgerBook>> GetGeneralLedgerBooks(DateOnly dateFrom, DateOnly dateTo, CancellationToken cancellationToken = default)
        {
            if (dateFrom > dateTo)
            {
                throw new ArgumentException("Date From must not be greater than Date To!");
            }

            var generalLedgerBooks = await _db
                .FilprideGeneralLedgerBooks
                .IgnoreQueryFilters()
                .Where(i => i.Date >= dateFrom && i.Date <= dateTo && i.IsPosted)
                .Include(i => i.Account)
                .OrderBy(i => i.ModuleType)
                .ThenBy(i => i.Date)
                .ThenBy(i => i.Reference)
                .ThenBy(i => i.GeneralLedgerBookId)
                .ToListAsync(cancellationToken);

            return generalLedgerBooks;
        }

        public async Task<Dictionary<string, DateOnly>> GetClearingDatesAsync(IReadOnlyCollection<FilprideGeneralLedgerBook> ledgerEntries, CancellationToken cancellationToken = default)
        {
            var collectionReferences = ledgerEntries
                .Where(gl => gl.ModuleType == nameof(ModuleType.Collection))
                .Select(gl => gl.Reference)
                .Distinct()
                .ToList();
            var disbursementReferences = ledgerEntries
                .Where(gl => gl.ModuleType == nameof(ModuleType.Disbursement))
                .Select(gl => gl.Reference)
                .Distinct()
                .ToList();

            var collectionReceipts = await _db.FilprideCollectionReceipts
                .Where(cr => cr.ClearedDate != null && collectionReferences.Contains(cr.CollectionReceiptNo!))
                .Select(cr => new { Reference = cr.CollectionReceiptNo!, ClearingDate = cr.ClearedDate!.Value })
                .ToListAsync(cancellationToken);
            var provisionalReceipts = await _db.FilprideProvisionalReceipts
                .Where(pr => pr.ClearedDate != null && collectionReferences.Contains(pr.SeriesNumber))
                .Select(pr => new { Reference = pr.SeriesNumber, ClearingDate = pr.ClearedDate!.Value })
                .ToListAsync(cancellationToken);
            var checkVouchers = await _db.FilprideCheckVoucherHeaders
                .Where(cv => cv.DcrDate != null && disbursementReferences.Contains(cv.CheckVoucherHeaderNo!))
                .Select(cv => new { Reference = cv.CheckVoucherHeaderNo!, ClearingDate = cv.DcrDate!.Value })
                .ToListAsync(cancellationToken);

            return collectionReceipts
                .Concat(provisionalReceipts)
                .Concat(checkVouchers)
                .ToDictionary(document => document.Reference, document => document.ClearingDate);
        }

        public async Task<Dictionary<string, decimal>> GetBalanceSheetAccountBalancesAsync(DateOnly monthEnd, CancellationToken cancellationToken = default)
        {
            var signedEntries =
                from entry in _db.FilprideGeneralLedgerBooks.IgnoreQueryFilters()
                join account in _db.FilprideChartOfAccounts.IgnoreQueryFilters()
                    on entry.AccountId equals account.AccountId
                where entry.Date <= monthEnd
                select new
                {
                    entry.AccountNo,
                    Amount = account.NormalBalance == nameof(NormalBalance.Debit)
                        ? entry.Debit - entry.Credit
                        : entry.Credit - entry.Debit
                };

            return await signedEntries
                .GroupBy(entry => entry.AccountNo)
                .Select(entries => new
                {
                    AccountNo = entries.Key,
                    Balance = entries.Sum(entry => entry.Amount)
                })
                .ToDictionaryAsync(entry => entry.AccountNo, entry => entry.Balance, cancellationToken);
        }

        public List<FilprideInventory> GetInventoryBooks(DateOnly dateFrom, DateOnly dateTo)
        {
            if (dateFrom > dateTo)
            {
                throw new ArgumentException("Date From must not be greater than Date To!");
            }

            var inventoryBooks = _db
             .FilprideInventories
             .Include(i => i.Product)
             .AsEnumerable()
             .Where(i => i.Date >= dateFrom && i.Date <= dateTo)
             .OrderBy(i => i.InventoryId)
             .ToList();

            return inventoryBooks;
        }

        public async Task<List<FilprideReceivingReport>> GetReceivingReportAsync(DateOnly? dateFrom, DateOnly? dateTo, string? selectedFiltering, CancellationToken cancellationToken = default)
        {
            if (dateFrom > dateTo)
            {
                throw new ArgumentException("Date From must not be greater than Date To!");
            }

            var receivingReportRepo = new ReceivingReportRepository(_db);
            var receivingReport = new List<FilprideReceivingReport>();

            switch (selectedFiltering)
            {
                case "UnpostedRR":
                    receivingReport = (List<FilprideReceivingReport>)await receivingReportRepo
                        .GetAllAsync(rr => rr.Date >= dateFrom && rr.Date <= dateTo && rr.PostedBy == null, cancellationToken);
                    break;
                case "POLiquidation":
                    receivingReport = (List<FilprideReceivingReport>)await receivingReportRepo
                        .GetAllAsync(rr => rr.DueDate >= dateFrom && rr.DueDate <= dateTo && rr.PostedBy != null, cancellationToken);
                    break;
            }

            return receivingReport;
        }

        public async Task<List<FilprideAuditTrail>> GetAuditTrails(DateOnly dateFrom, DateOnly dateTo)
        {
            if (dateFrom > dateTo)
            {
                throw new ArgumentException("Date From must not be greater than Date To!");
            }

            var auditTrailBooks = await _db
                .FilprideAuditTrails
                .Where(a => DateOnly.FromDateTime(a.Date) >= dateFrom && DateOnly.FromDateTime(a.Date) <= dateTo)
                .OrderBy(a => a.Date)
                .ToListAsync();

            return auditTrailBooks;
        }

        public async Task<List<FilprideCustomerOrderSlip>> GetCosUnservedVolume(DateOnly dateFrom, DateOnly dateTo)
        {
            if (dateFrom > dateTo)
            {
                throw new ArgumentException("Date From must not be greater than Date To!");
            }

            return await _db.FilprideCustomerOrderSlips
                .Include(a => a.Customer)
                .Include(a => a.Product)
                .Where(a => a.Date >= dateFrom
                            && a.Date <= dateTo
                            && a.Status != nameof(CosStatus.Closed)
                            && a.Status != nameof(CosStatus.Completed)
                            && a.Status != nameof(CosStatus.Disapproved))
                .OrderBy(a => a.Date)
                .ToListAsync();
        }

        public async Task<List<SalesReportViewModel>> GetSalesReport(DateOnly dateFrom, DateOnly dateTo, List<int>? commissioneeIds = null, string statusFilter = "ValidOnly", CancellationToken cancellationToken = default)
        {
            if (dateFrom > dateTo)
            {
                throw new ArgumentException("Date From must not be greater than Date To!");
            }

            var deliveryReceiptsQuery = _db.FilprideDeliveryReceipts
                .Where(dr =>
                             dr.DeliveredDate >= dateFrom &&
                             dr.DeliveredDate <= dateTo
                             && (commissioneeIds == null || commissioneeIds.Contains(dr.CommissioneeId!.Value)));

            // Apply status filter
            if (statusFilter == "ValidOnly")
            {
                deliveryReceiptsQuery = deliveryReceiptsQuery.Where(dr => dr.Status == nameof(DRStatus.ForInvoicing) || dr.Status == nameof(DRStatus.Invoiced));
            }
            else if (statusFilter == "InvalidOnly")
            {
                deliveryReceiptsQuery = deliveryReceiptsQuery.Where(dr => dr.Status == nameof(DRStatus.Voided));
            }
            // "All" returns all status records

            var deliveryReceipts = await deliveryReceiptsQuery
                .Include(dr => dr.CustomerOrderSlip!.Product)
                .Include(dr => dr.CustomerOrderSlip).ThenInclude(cos => cos!.Commissionee)
                .Include(dr => dr.Customer)
                .Include(dr => dr.Details).ThenInclude(detail => detail.PurchaseOrder)
                .Include(dr => dr.PurchaseOrder)
                .OrderBy(dr => dr.DeliveredDate)
                .ThenBy(dr => dr.DeliveryReceiptNo)
                .ToListAsync(cancellationToken);

            // Fetch all sales invoices within the date range
            var salesInvoicesQuery = _db.FilprideSalesInvoices
                .Where(si => si.Status == nameof(Status.Posted)
                             && si.TransactionDate >= dateFrom
                             && si.TransactionDate <= dateTo);

            var salesInvoices = salesInvoicesQuery
                .Include(si => si.DeliveryReceipt)
                .ToList();

            // Create a result list to hold the combined data
            var result = new List<SalesReportViewModel>();

            // Iterate through each delivery receipt
            foreach (var dr in deliveryReceipts)
            {
                // Find the related sales invoice (if it exists)
                var relatedSalesInvoice = salesInvoices.FirstOrDefault(si => si.DeliveryReceiptId == dr.DeliveryReceiptId);

                // Add a new SalesReportViewModel to the result list
                result.Add(new SalesReportViewModel
                {
                    DeliveryReceipt = dr,
                    SalesInvoice = relatedSalesInvoice // This will be null if no related sales invoice exists
                });
            }

            return result;
        }

        public async Task<List<FilprideSalesInvoice>> GetSalesInvoiceReport(DateOnly dateFrom, DateOnly dateTo, string statusFilter = "ValidOnly",
            CancellationToken cancellationToken = default)
        {
            if (dateFrom > dateTo)
            {
                throw new ArgumentException("Date From must not be greater than Date To!");
            }

            var query = _db.FilprideSalesInvoices
                .Where(si => si.TransactionDate >= dateFrom && si.TransactionDate <= dateTo);

            // Apply status filter
            if (statusFilter == "ValidOnly")
            {
                query = query.Where(si => si.Status == nameof(Status.Posted));
            }
            else if (statusFilter == "InvalidOnly")
            {
                query = query.Where(si => si.Status == nameof(Status.Voided));
            }
            // "All" returns Posted, Voided, and Canceled records

            var salesInvoices = await query
                .Include(si => si.Product)
                .Include(si => si.Customer)
                .Include(si => si.PurchaseOrder)
                .Include(si => si.CustomerOrderSlip)
                .Include(si => si.DeliveryReceipt)
                    .ThenInclude(dr => dr!.CustomerOrderSlip)
                .Include(si => si.DeliveryReceipt)
                    .ThenInclude(dr => dr!.Details)
                    .ThenInclude(detail => detail.PurchaseOrder)
                .OrderBy(si => si.TransactionDate)
                .ToListAsync(cancellationToken);

            return salesInvoices;
        }

        public async Task<List<FilprideServiceInvoice>> GetServiceInvoiceReport(DateOnly dateFrom, DateOnly dateTo, string statusFilter = "ValidOnly", CancellationToken cancellationToken = default)
        {
            if (dateFrom > dateTo)
            {
                throw new ArgumentException("Date From must not be greater than Date To!");
            }

            var query = _db.FilprideServiceInvoices
                .Where(dr =>
                             dr.Period >= dateFrom &&
                             dr.Period <= dateTo);

            // Apply status filter
            if (statusFilter == "ValidOnly")
            {
                query = query.Where(dr => dr.Status == nameof(Status.Posted));
            }
            else if (statusFilter == "InvalidOnly")
            {
                query = query.Where(dr => dr.Status == nameof(Status.Voided));
            }
            // "All" returns Posted, Voided, and Canceled records

            var serviceInvoices = await query
                .Include(dr => dr.Customer)
                .Include(dr => dr.Service)
                .OrderBy(p => p.ServiceInvoiceNo)
                .ToListAsync(cancellationToken);

            return serviceInvoices;
        }

        public async Task<List<FilpridePurchaseOrder>> GetPurchaseOrderReport(DateOnly dateFrom, DateOnly dateTo, string statusFilter = "ValidOnly", CancellationToken cancellationToken = default)
        {
            if (dateFrom > dateTo)
            {
                throw new ArgumentException("Date From must not be greater than Date To!");
            }

            var query = _db.FilpridePurchaseOrders
                .Where(p => p.Date >= dateFrom && p.Date <= dateTo);

            // Apply status filter
            if (statusFilter == "ValidOnly")
            {
                query = query.Where(p => p.Status == nameof(Status.Posted));
            }
            else if (statusFilter == "InvalidOnly")
            {
                query = query.Where(p => p.Status == nameof(Status.Voided));
            }
            // "All" returns Posted, Voided, and Canceled records

            var purchaseOrder = await query
                .Include(p => p.Supplier)
                .Include(p => p.Product)
                .OrderBy(p => p.Date)
                .ToListAsync(cancellationToken);

            return purchaseOrder;
        }


        public async Task<List<FilprideCheckVoucherHeader>> GetClearedDisbursementReport(DateOnly dateFrom, DateOnly dateTo, CancellationToken cancellationToken = default)
        {
            if (dateFrom > dateTo)
            {
                throw new ArgumentException("Date From must not be greater than Date To!");
            }

            var checkVoucherHeader = await _db.FilprideCheckVoucherHeaders
                .AsNoTracking()
                .Where(cd =>
                    cd.DcrDate >= dateFrom && cd.DcrDate <= dateTo &&
                    cd.Status == nameof(Status.Posted) &&
                    cd.CvType != nameof(CVType.Invoicing))
                .Include(cd => cd.BankAccount)
                .Include(cd => cd.Details)
                .OrderBy(cd => cd.Date)
                .AsSplitQuery()
                .ToListAsync(cancellationToken);

            return checkVoucherHeader;
        }

        public async Task<List<FilprideReceivingReport>> GetPurchaseReport(DateOnly dateFrom,
            DateOnly dateTo,
            List<int>? customerIds = null,
            List<int>? commissioneeIds = null,
            string dateSelectionType = "RRDate",
            string statusFilter = "ValidOnly",
            CancellationToken cancellationToken = default)
        {
            if (dateFrom > dateTo)
            {
                throw new ArgumentException("Date From must not be greater than Date To!");
            }

            // Base query without date filter yet
            var receivingReportsQuery = _db.FilprideReceivingReports
                .Where(rr => (customerIds == null || customerIds.Contains(rr.DeliveryReceipt!.CustomerId))
                            && (commissioneeIds == null || commissioneeIds.Contains(rr.DeliveryReceipt!.CommissioneeId!.Value)));

            // Apply status filter
            if (statusFilter == "ValidOnly")
            {
                receivingReportsQuery = receivingReportsQuery.Where(rr => rr.Status == nameof(Status.Posted));
            }
            else if (statusFilter == "InvalidOnly")
            {
                receivingReportsQuery = receivingReportsQuery.Where(rr => rr.Status == nameof(Status.Voided));
            }
            // "All" returns Posted, Voided, and Canceled records

            // Apply date filter based on dateSelectionType
            if (dateSelectionType == "RRDate")
            {
                // Filter by Receiving Report Date (original behavior)
                receivingReportsQuery = receivingReportsQuery
                    .Where(rr => rr.Date >= dateFrom && rr.Date <= dateTo);
            }
            else if (dateSelectionType == "SupplierSIDate")
            {
                // Filter by Supplier Invoice/SI Date instead
                receivingReportsQuery = receivingReportsQuery
                    .Where(rr => rr.SupplierInvoiceDate >= dateFrom
                              && rr.SupplierInvoiceDate <= dateTo);
            }

            // Include necessary related entities
            var receivingReports = await receivingReportsQuery
                .Include(rr => rr.PurchaseOrder)
                    .ThenInclude(po => po!.Supplier)
                .Include(rr => rr.PurchaseOrder)
                    .ThenInclude(po => po!.Product)
                .Include(rr => rr.DeliveryReceipt)
                    .ThenInclude(dr => dr!.CustomerOrderSlip)
                        .ThenInclude(cos => cos!.PickUpPoint)
                .Include(rr => rr.DeliveryReceipt)
                    .ThenInclude(dr => dr!.CustomerOrderSlip)
                        .ThenInclude(cos => cos!.Commissionee)
                .Include(rr => rr.DeliveryReceipt)
                    .ThenInclude(dr => dr!.Customer)
                .Include(rr => rr.DeliveryReceipt)
                    .ThenInclude(dr => dr!.Hauler)
                .ToListAsync(cancellationToken);

            return receivingReports
                .OrderBy(rr => rr.Date)
                .ThenBy(rr => rr.ReceivingReportNo)
                .ThenBy(rr => rr.PONo)
                .ToList();
        }

        public async Task<List<FilprideDeliveryReceipt>> GetGrossMarginReport(
            DateOnly dateFrom,
            DateOnly dateTo,
            List<int>? customers = null,
            List<int>? commissionee = null,
            CancellationToken cancellationToken = default)
        {
            if (dateFrom > dateTo)
            {
                throw new ArgumentException("Date From must not be greater than Date To!");
            }

            // Base query without date filter yet
            var deliveryReceiptsQuery = _db.FilprideDeliveryReceipts
                .Where(x => x.DeliveredDate >= dateFrom && x.DeliveredDate <= dateTo
                            && x.Status != nameof(Status.Canceled)
                            && x.Status != nameof(Status.Voided));

            // Apply customer filter if provided
            if (customers != null && customers.Count > 0)
            {
                deliveryReceiptsQuery = deliveryReceiptsQuery
                    .Where(x => customers.Contains(x.CustomerId));
            }

            if (commissionee != null && commissionee.Count > 0)
            {
                deliveryReceiptsQuery = deliveryReceiptsQuery
                    .Where(x => x.CustomerOrderSlip != null
                            && x.CustomerOrderSlip.CommissioneeId.HasValue
                            && commissionee.Contains(x.CustomerOrderSlip.CommissioneeId.Value));
            }
            var deliveryReceipts = await deliveryReceiptsQuery
                .Include(x => x.PurchaseOrder)
                    .ThenInclude(x => x!.Supplier)
                .Include(x => x.PurchaseOrder)
                    .ThenInclude(x => x!.Product)
                .Include(x => x.Details)
                    .ThenInclude(x => x.PurchaseOrder)
                    .ThenInclude(x => x!.Supplier)
                .Include(x => x.Details)
                    .ThenInclude(x => x.PurchaseOrder)
                    .ThenInclude(x => x!.Product)
                .Include(x => x.CustomerOrderSlip)
                    .ThenInclude(x => x!.PickUpPoint)
                .Include(x => x.CustomerOrderSlip)
                    .ThenInclude(x => x!.Commissionee)
                .Include(x => x.Customer)
                .Include(x => x.Hauler)
                .ToListAsync(cancellationToken);

            return deliveryReceipts
                .OrderBy(x => x.DeliveredDate)
                .ThenBy(x => x.DeliveryReceiptNo)
                .ToList();
        }

        public async Task<List<FilprideCollectionReceipt>> GetCollectionReceiptReport(DateOnly dateFrom, DateOnly dateTo, string dateSelectionType = "CollectionDate", string statusFilter = "ValidOnly", CancellationToken cancellationToken = default)
        {
            if (dateFrom > dateTo)
            {
                throw new ArgumentException("Date From must not be greater than Date To!");
            }

            var query = _db.FilprideCollectionReceipts.AsNoTracking();

            query = dateSelectionType == "CheckDate"
                ? query.Where(cr => cr.CheckDate.HasValue && cr.CheckDate.Value >= dateFrom && cr.CheckDate.Value <= dateTo)
                : query.Where(cr => cr.TransactionDate >= dateFrom && cr.TransactionDate <= dateTo);

            // Apply status filter
            if (statusFilter == "ValidOnly")
            {
                query = query.Where(cr => cr.VoidedBy == null && cr.CanceledBy == null);
            }
            else if (statusFilter == "InvalidOnly")
            {
                query = query.Where(cr => cr.VoidedBy != null);
            }
            // "All" returns all records

            var collectionReceipts = await query
                .Include(cr => cr.SalesInvoice)
                .ThenInclude(si => si!.CustomerOrderSlip)
                .Include(cr => cr.Customer)
                .Include(cr => cr.ServiceInvoice)
                .Include(cr => cr.BankAccount)
                .AsSplitQuery()
                .OrderBy(cr => cr.Customer!.CustomerCode)
                .ThenBy(cr => cr.Customer!.CustomerName)
                .ThenBy(cr => cr.Customer!.CustomerType)
                .ToListAsync(cancellationToken);

            return collectionReceipts;
        }

        public async Task<List<FilprideReceivingReport>> GetTradePayableReport(DateOnly dateFrom, DateOnly dateTo, CancellationToken cancellationToken = default)
        {
            if (dateFrom > dateTo)
            {
                throw new ArgumentException("Date From must not be greater than Date To!");
            }

            var receivingReports = await _db.FilprideReceivingReports
                .Include(rr => rr.PurchaseOrder).ThenInclude(po => po!.Supplier)
                .Where(rr => rr.Date <= dateTo)
                .OrderBy(rr => rr.Date.Year)
                .ThenBy(rr => rr.Date.Month)
                .ThenBy(rr => rr.PurchaseOrder!.Supplier!.SupplierName)
                .ToListAsync(cancellationToken);

            return receivingReports;
        }

        public async Task<List<FilprideDeliveryReceipt>> GetHaulerPayableReport(DateOnly dateFrom, DateOnly dateTo, CancellationToken cancellationToken = default)
        {
            if (dateFrom > dateTo)
            {
                throw new ArgumentException("Date From must not be greater than Date To!");
            }

            var deliveryReceipts = await _db.FilprideDeliveryReceipts
                .Include(dr => dr.PurchaseOrder).ThenInclude(po => po!.Supplier)
                .Include(dr => dr.Hauler)
                .Where(dr => dr.DeliveredDate <= dateTo && dr.DeliveredDate != null && dr.HaulerId != null && dr.FreightAmount > 0m)
                .OrderBy(dr => dr.DeliveredDate!.Value.Year)
                .ThenBy(dr => dr.DeliveredDate!.Value.Month)
                .ThenBy(dr => dr.Hauler!.SupplierName)
                .ToListAsync(cancellationToken);

            return deliveryReceipts;
        }

        public async Task<List<FilpridePurchaseOrder>> GetApReport(DateOnly monthYear, CancellationToken cancellationToken = default)
        {
            var periodStart = new DateOnly(monthYear.Year, monthYear.Month, 1);
            var periodEnd = periodStart.AddMonths(1).AddDays(-1);

            var purchaseOrders = await _db.FilpridePurchaseOrders
                .AsNoTracking()
                .AsSplitQuery()
                .Include(po => po.ReceivingReports!
                    .Where(rr => rr.Status == nameof(Status.Posted)))
                .Include(po => po.Product)
                .Include(po => po.Supplier)
                .Include(po => po.PickUpPoint)
                .Where(po => !po.IsSubPo)
                .Where(po => po.Date <= periodEnd)
                .Where(po => (po.Status == nameof(Status.Posted) || po.Status == nameof(Status.Closed) && po.QuantityReceived > 0)
                             && (
                                 // POs created in the monthYear
                                 (po.Date.Year == monthYear.Year && po.Date.Month == monthYear.Month)
                                 // OR POs with at least one RR in monthYear
                                 || po.ReceivingReports!.Any(rr => rr.Status == nameof(Status.Posted)
                                                                   && rr.Date.Year == monthYear.Year
                                                                   && rr.Date.Month == monthYear.Month)
                                 // OR open POs with outstanding balance as of the selected month
                                 || (!po.IsClosed
                                     && po.Date < periodStart
                                     && po.Quantity > po.ReceivingReports!
                                         .Where(rr => rr.Status == nameof(Status.Posted) && rr.Date <= periodEnd)
                                         .Sum(rr => rr.QuantityReceived))
                             ))
                .OrderBy(po => po.Date)
                .ThenBy(po => po.PurchaseOrderNo)
                .ToListAsync(cancellationToken);

            return purchaseOrders;
        }

        public async Task<List<FilprideSalesInvoice>> GetARPerCustomerReport(DateOnly dateFrom, DateOnly dateTo, List<int>? customerIds = null, string statusFilter = "ValidOnly", CancellationToken cancellationToken = default)
        {
            if (dateFrom > dateTo)
            {
                throw new ArgumentException("Date From must not be greater than Date To!");
            }

            var salesInvoiceQuery = _db.FilprideSalesInvoices
                .Where(x => (customerIds == null || customerIds.Contains(x.CustomerId))
                            && x.TransactionDate >= dateFrom && x.TransactionDate <= dateTo);

            // Apply status filter
            if (statusFilter == "ValidOnly")
            {
                salesInvoiceQuery = salesInvoiceQuery.Where(x => x.Status == nameof(Status.Posted));
            }
            else if (statusFilter == "InvalidOnly")
            {
                salesInvoiceQuery = salesInvoiceQuery.Where(x => x.Status == nameof(Status.Voided));
            }
            // "All" returns Posted, Voided, and Canceled records

            // Include necessary related entities
            var salesInvoices = await salesInvoiceQuery
                .Include(si => si.Product)
                .Include(si => si.Customer)
                .Include(si => si.DeliveryReceipt).ThenInclude(dr => dr!.Hauler)
                .Include(si => si.CustomerOrderSlip)
                .ToListAsync(cancellationToken);

            return salesInvoices.OrderBy(rr => rr.TransactionDate).ToList();
        }

        public async Task<DateOnly?> GetBeginningReceivablesDateAsync(CancellationToken cancellationToken = default)
        {
            return await _db.FilprideSalesInvoices
                .Where(si => si.PostedBy != null && si.SalesInvoiceNo!.StartsWith("SIBEG"))
                .MaxAsync(si => (DateOnly?)si.TransactionDate, cancellationToken);
        }

        public async Task<List<OpenReceivableViewModel>> GetOpenReceivablesAsync(DateOnly asOf, DateOnly? invoicesFrom = null, int? customerId = null, CancellationToken cancellationToken = default)
        {
            if (invoicesFrom > asOf)
            {
                throw new ArgumentException("Invoices Dated From must not be later than the As of Date!");
            }

            // Invoices keep only their latest totals, so collections and memos dated after the as-of date are taken back out.
            var laterCollections = await _db.FilprideCollectionReceiptDetails
                .Where(detail => detail.FilprideCollectionReceipt!.TransactionDate > asOf
                                 && detail.FilprideCollectionReceipt.Status != nameof(CollectionReceiptStatus.Canceled)
                                 && detail.FilprideCollectionReceipt.Status != nameof(CollectionReceiptStatus.Voided))
                .GroupBy(detail => detail.InvoiceNo)
                .Select(group => new { InvoiceNo = group.Key, Amount = group.Sum(detail => detail.Amount) })
                .ToDictionaryAsync(collection => collection.InvoiceNo, collection => collection.Amount, cancellationToken);

            var laterDebitMemos = await _db.FilprideDebitMemos
                .Where(dm => dm.TransactionDate > asOf && dm.Status == nameof(DmCmStatus.Posted))
                .Select(dm => new
                {
                    InvoiceNo = dm.SalesInvoice != null ? dm.SalesInvoice.SalesInvoiceNo! : dm.ServiceInvoice!.ServiceInvoiceNo,
                    Amount = dm.DebitAmount
                })
                .ToListAsync(cancellationToken);
            var laterCreditMemos = await _db.FilprideCreditMemos
                .Where(cm => cm.TransactionDate > asOf && cm.Status == nameof(DmCmStatus.Posted))
                .Select(cm => new
                {
                    InvoiceNo = cm.SalesInvoice != null ? cm.SalesInvoice.SalesInvoiceNo! : cm.ServiceInvoice!.ServiceInvoiceNo,
                    Amount = -Math.Abs(cm.CreditAmount)
                })
                .ToListAsync(cancellationToken);
            var laterMemos = laterDebitMemos
                .Concat(laterCreditMemos)
                .GroupBy(memo => memo.InvoiceNo)
                .ToDictionary(group => group.Key, group => group.Sum(memo => memo.Amount));

            var invoiceNosWithLaterActivity = laterCollections.Keys.Union(laterMemos.Keys).ToList();

            // An invoice flagged as paid without a paid amount has no collection on record, so it is not reported as open.
            var salesInvoices = await _db.FilprideSalesInvoices
                .Where(si => si.PostedBy != null
                             && si.TransactionDate <= asOf
                             && (invoicesFrom == null || si.TransactionDate >= invoicesFrom)
                             && (customerId == null || si.CustomerId == customerId)
                             && (!si.IsPaid || si.AmountPaid > 0m)
                             && (si.Amount - si.Discount + si.DebitAmount - si.CreditAmount - si.AmountPaid > 0m
                                 || invoiceNosWithLaterActivity.Contains(si.SalesInvoiceNo!)))
                .Select(si => new OpenReceivableViewModel
                {
                    AsOf = asOf,
                    CustomerName = si.CustomerOrderSlip != null ? si.CustomerOrderSlip.CustomerName : si.Customer!.CustomerName,
                    CustomerType = si.CustomerOrderSlip != null ? si.CustomerOrderSlip.CustomerType : si.Customer!.CustomerType,
                    Terms = si.Terms,
                    IsWithholding = si.Customer!.WithHoldingTax,
                    VatType = si.CustomerOrderSlip != null ? si.CustomerOrderSlip.VatType : SD.VatType_Vatable,
                    EwtPercent = si.CustomerOrderSlip != null && !si.CustomerOrderSlip.HasEWT
                        ? 0m
                        : si.DeliveryReceipt != null ? si.DeliveryReceipt.CwtPercent : 0.0100m,
                    RetentionRate = si.Customer.RetentionRate ?? 0m,
                    InvoiceDate = si.TransactionDate,
                    DueDate = si.DueDate,
                    InvoiceNo = si.SalesInvoiceNo!,
                    DeliveryReceiptNo = si.DeliveryReceipt != null ? si.DeliveryReceipt.DeliveryReceiptNo : null,
                    Amount = si.Amount,
                    Discount = si.Discount,
                    MemoAmount = si.DebitAmount - si.CreditAmount,
                    AmountPaid = si.AmountPaid
                })
                .ToListAsync(cancellationToken);

            var serviceInvoices = await _db.FilprideServiceInvoices
                .Where(sv => sv.PostedBy != null
                             && sv.Period <= asOf
                             && (invoicesFrom == null || sv.Period >= invoicesFrom)
                             && (customerId == null || sv.CustomerId == customerId)
                             && (!sv.IsPaid || sv.AmountPaid > 0m)
                             && (sv.Total - sv.Discount + sv.DebitAmount - sv.CreditAmount - sv.AmountPaid > 0m
                                 || invoiceNosWithLaterActivity.Contains(sv.ServiceInvoiceNo)))
                .Select(sv => new OpenReceivableViewModel
                {
                    AsOf = asOf,
                    CustomerName = sv.CustomerName,
                    CustomerType = sv.Customer!.CustomerType,
                    IsWithholding = sv.HasEwt,
                    VatType = sv.VatType,
                    EwtPercent = sv.HasEwt ? sv.ServicePercent / 100m : 0m,
                    RetentionRate = sv.Customer.RetentionRate ?? 0m,
                    InvoiceDate = sv.Period,
                    DueDate = sv.DueDate,
                    InvoiceNo = sv.ServiceInvoiceNo,
                    DeliveryReceiptNo = sv.DeliveryReceipt != null ? sv.DeliveryReceipt.DeliveryReceiptNo : null,
                    Amount = sv.Total,
                    Discount = sv.Discount,
                    MemoAmount = sv.DebitAmount - sv.CreditAmount,
                    AmountPaid = sv.AmountPaid
                })
                .ToListAsync(cancellationToken);

            var invoices = salesInvoices.Concat(serviceInvoices).ToList();

            foreach (var invoice in invoices)
            {
                invoice.AmountPaid -= laterCollections.GetValueOrDefault(invoice.InvoiceNo);
                invoice.MemoAmount -= laterMemos.GetValueOrDefault(invoice.InvoiceNo);
            }

            return invoices
                .Where(invoice => invoice.Balance > 0m)
                .OrderBy(invoice => invoice.InvoiceDate)
                .ThenBy(invoice => invoice.InvoiceNo)
                .ToList();
        }

        public async Task<List<FilprideJournalVoucherDetail>> GetJournalVoucherReport(DateOnly dateFrom,
            DateOnly dateTo, string statusFilter = "ValidOnly", CancellationToken cancellationToken = default)
        {
            if (dateFrom > dateTo)
            {
                throw new ArgumentException("Date From must not be greater than Date To!");
            }

            var query = _db.FilprideJournalVoucherDetails
                .Include(jvd => jvd.JournalVoucherHeader)
                .ThenInclude(jvh => jvh!.CheckVoucherHeader)
                .Where(x => x.JournalVoucherHeader!.Date >= dateFrom
                            && x.JournalVoucherHeader.Date <= dateTo);

            // Apply status filter
            if (statusFilter == "ValidOnly")
            {
                query = query.Where(x => x.JournalVoucherHeader!.PostedBy != null);
            }
            else if (statusFilter == "InvalidOnly")
            {
                query = query.Where(x => x.JournalVoucherHeader!.VoidedBy != null);
            }
            // "All" returns all records without filtering

            var journalVoucherDetails = await query
                .OrderBy(jvd => jvd.JournalVoucherHeader!.Date)
                .ThenBy(jvd => jvd.JournalVoucherHeader!.JournalVoucherHeaderNo)
                .ToListAsync(cancellationToken);


            return journalVoucherDetails;
        }

        public async Task<List<FilprideCustomerOrderSlip>> GetCustomerOrderSlipReport(DateOnly dateFrom, DateOnly dateTo, string statusFilter = "ValidOnly", CancellationToken cancellationToken = default)
        {
            if (dateFrom > dateTo)
            {
                throw new ArgumentException("Date From must not be greater than Date To!");
            }

            var query = _db.FilprideCustomerOrderSlips
                .Where(dr =>
                             dr.Date >= dateFrom &&
                             dr.Date <= dateTo);

            if (statusFilter == "ValidOnly")
            {
                query = query.Where(cos =>
                    cos.Status != nameof(CosStatus.Closed) &&
                    cos.Status != nameof(CosStatus.Disapproved) &&
                    cos.Status != nameof(CosStatus.Expired));
            }
            else if (statusFilter == "InvalidOnly")
            {
                query = query.Where(cos =>
                    cos.Status == nameof(CosStatus.Closed) ||
                    cos.Status == nameof(CosStatus.Disapproved) ||
                    cos.Status == nameof(CosStatus.Expired));
            }

            var customerOrderSlip = await query
                .Include(cos => cos.Customer)
                .Include(cos => cos.Hauler)
                .Include(cos => cos.Product)
                .Include(cos => cos.Supplier)
                .Include(cos => cos.PickUpPoint)
                .Include(cos => cos.PurchaseOrder).ThenInclude(po => po!.Product)
                .Include(cos => cos.PurchaseOrder).ThenInclude(po => po!.Supplier)
                .Include(cos => cos.AppointedSuppliers)
                .OrderBy(p => p.CustomerOrderSlipNo)
                .ToListAsync(cancellationToken);

            return customerOrderSlip;
        }
    }
}
