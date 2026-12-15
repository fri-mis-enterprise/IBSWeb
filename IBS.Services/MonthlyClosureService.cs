using IBS.DataAccess.Data;
using IBS.DataAccess.Repository.IRepository;
using IBS.Models.Enums;
using IBS.Models.Filpride.AccountsPayable;
using IBS.Models.Filpride.Books;
using IBS.Models.Filpride;
using IBS.Utility.Helpers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace IBS.Services
{
    public interface IMonthlyClosureService
    {
        Task CloseAsync(DateOnly monthDate, string user, CancellationToken cancellationToken = default);

        Task OpenAsync(DateOnly monthDate, string user, CancellationToken cancellationToken = default);
    }

    public class MonthlyClosureService : IMonthlyClosureService
    {
        private readonly ApplicationDbContext _dbContext;

        private readonly ILogger<MonthlyClosureService> _logger;

        private readonly IUnitOfWork _unitOfWork;

        public MonthlyClosureService(ApplicationDbContext dbContext,
            ILogger<MonthlyClosureService> logger,
            IUnitOfWork unitOfWork)
        {
            _dbContext = dbContext;
            _logger = logger;
            _unitOfWork = unitOfWork;
        }

        public async Task CloseAsync(DateOnly monthDate, string user, CancellationToken cancellationToken = default)
        {
            await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                var isMonthAlreadyLocked = await _unitOfWork.IsPeriodPostedAsync(monthDate, cancellationToken);

                if (!isMonthAlreadyLocked)
                {
                    throw new InvalidOperationException($"{monthDate:MMMM yyyy} is not locked.");
                }

                await ValidateClosureSequenceAsync(monthDate, cancellationToken);

                var hasUnliftedDrs = await _dbContext.FilprideDeliveryReceipts
                    .AnyAsync(x =>
                                   x.Date.Month == monthDate.Month &&
                                   x.Date.Year == monthDate.Year &&
                                   x.VoidedBy == null &&
                                   x.CanceledBy == null &&
                                   !x.HasReceivingReport, cancellationToken);

                if (hasUnliftedDrs)
                {
                    throw new InvalidOperationException($"There are still unlifted DRs for {monthDate:MMMM yyyy}. " +
                                                        $"Closing for this month cannot proceed.");
                }

                //await AutoReversalForCvWithoutDcrDate(monthDate, cancellationToken);
                await ComputeNibit(monthDate, cancellationToken);
                await RecordGlPeriodBalance(monthDate, cancellationToken);

                var periodStart = new DateOnly(monthDate.Year, monthDate.Month, 1);
                var nextPeriod = periodStart.AddMonths(1);
                await ProcessAmortization(nextPeriod, cancellationToken);
                await ReverseTheJvEntries(periodStart, cancellationToken);

                await _dbContext.SaveChangesAsync(cancellationToken);

                await transaction.CommitAsync(cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, ex.Message);
                await transaction.RollbackAsync(cancellationToken);
                throw;
            }
        }

        private async Task ValidateClosureSequenceAsync(DateOnly monthDate, CancellationToken cancellationToken)
        {
            var closedMonths = await _dbContext.FilprideGlPeriodBalances
                .Where(b =>
                    b.FiscalYear == monthDate.Year &&
                    b.IsClosed)
                .Select(b => b.FiscalPeriod)
                .Distinct()
                .ToListAsync(cancellationToken);

            if (closedMonths.Contains(monthDate.Month))
            {
                throw new InvalidOperationException($"{monthDate:MMMM yyyy} is already closed.");
            }

            var firstLaterClosedMonth = closedMonths
                .Where(month => month > monthDate.Month)
                .OrderBy(month => month)
                .FirstOrDefault();

            if (firstLaterClosedMonth != 0)
            {
                var laterClosedPeriod = new DateOnly(monthDate.Year, firstLaterClosedMonth, 1);
                throw new InvalidOperationException(
                    $"{laterClosedPeriod:MMMM yyyy} is already closed. Reopen {monthDate:MMMM yyyy} and later periods before closing {monthDate:MMMM yyyy}.");
            }

            var firstUnclosedMonth = Enumerable.Range(1, monthDate.Month - 1)
                .FirstOrDefault(month => !closedMonths.Contains(month));

            if (firstUnclosedMonth != 0)
            {
                var unclosedPeriod = new DateOnly(monthDate.Year, firstUnclosedMonth, 1);
                throw new InvalidOperationException(
                    $"Close {unclosedPeriod:MMMM yyyy} before closing {monthDate:MMMM yyyy}.");
            }

            if (monthDate.Month != 1)
            {
                return;
            }

            var hasEarlierClosedPeriod = await _dbContext.FilprideGlPeriodBalances
                .AnyAsync(b => b.IsClosed && b.FiscalYear < monthDate.Year, cancellationToken);

            if (!hasEarlierClosedPeriod)
            {
                return;
            }

            var previousPeriod = monthDate.AddMonths(-1);
            var isPreviousPeriodClosed = await _dbContext.FilprideGlPeriodBalances
                .AnyAsync(b =>
                    b.IsClosed &&
                    b.FiscalYear == previousPeriod.Year &&
                    b.FiscalPeriod == previousPeriod.Month, cancellationToken);

            if (!isPreviousPeriodClosed)
            {
                throw new InvalidOperationException(
                    $"Close {previousPeriod:MMMM yyyy} before closing {monthDate:MMMM yyyy}.");
            }
        }

        private async Task AutoReversalForCvWithoutDcrDate(DateOnly periodMonth, CancellationToken cancellationToken)
        {
            try
            {
                var endOfPreviousMonth = periodMonth.AddDays(-1);

                var disbursementsWithoutDcrDate = await _dbContext.FilprideCheckVoucherHeaders
                    .Where(cv =>

                        cv.Date.Month == periodMonth.Month &&
                        cv.Date.Year == periodMonth.Year &&
                        cv.CvType != nameof(CVType.Invoicing) &&
                        cv.PostedBy != null &&
                        cv.DcrDate == null
                    )
                    .ToListAsync(cancellationToken);

                if (disbursementsWithoutDcrDate.Count == 0)
                {
                    return;
                }

                foreach (var cv in disbursementsWithoutDcrDate)
                {
                    var accountTitlesDto = await _unitOfWork.FilprideCheckVoucher.GetListOfAccountTitleDto(cancellationToken);
                    var ledgers = new List<FilprideGeneralLedgerBook>();
                    var details = await _dbContext.FilprideCheckVoucherDetails
                        .Where(cvd => cvd.CheckVoucherHeaderId == cv.CheckVoucherHeaderId && !cvd.IsDisplayEntry)
                        .ToListAsync(cancellationToken);

                    foreach (var detail in details)
                    {
                        var account = accountTitlesDto.Find(c => c.AccountNumber == detail.AccountNo)
                                      ?? throw new ArgumentException($"Account title '{detail.AccountNo}' not found.");

                        ledgers.Add(new FilprideGeneralLedgerBook
                        {
                            Date = endOfPreviousMonth,
                            Reference = cv.CheckVoucherHeaderNo!,
                            Description = cv.Particulars!,
                            AccountId = account.AccountId,
                            AccountNo = account.AccountNumber,
                            AccountTitle = account.AccountName,
                            Debit = detail.Credit,
                            Credit = detail.Debit,
                            CreatedBy = "SYSTEM GENERATED",
                            CreatedDate = DateTimeHelper.GetCurrentPhilippineTime(),
                            SubAccountId = detail.SubAccountId,
                            SubAccountType = detail.SubAccountType,
                            SubAccountName = detail.SubAccountName,
                            ModuleType = nameof(ModuleType.Disbursement)
                        });

                        ledgers.Add(new FilprideGeneralLedgerBook
                        {
                            Date = periodMonth,
                            Reference = cv.CheckVoucherHeaderNo!,
                            Description = cv.Particulars!,
                            AccountId = account.AccountId,
                            AccountNo = account.AccountNumber,
                            AccountTitle = account.AccountName,
                            Debit = detail.Debit,
                            Credit = detail.Credit,
                            CreatedBy = "SYSTEM GENERATED",
                            CreatedDate = DateTimeHelper.GetCurrentPhilippineTime(),
                            SubAccountId = detail.SubAccountId,
                            SubAccountType = detail.SubAccountType,
                            SubAccountName = detail.SubAccountName,
                            ModuleType = nameof(ModuleType.Disbursement)
                        });

                        if (!_unitOfWork.FilprideCheckVoucher.IsJournalEntriesBalanced(ledgers))
                        {
                            throw new ArgumentException("Debit and Credit is not equal, check your entries.");
                        }
                    }

                    if (cv.SupplierId.HasValue)
                    {
                        ledgers.SetCounterparty(
                            CounterpartyType.Supplier,
                            cv.SupplierId,
                            cv.SupplierName ?? cv.Payee);
                    }

                    await _dbContext.FilprideGeneralLedgerBooks.AddRangeAsync(ledgers, cancellationToken);
                    await _dbContext.SaveChangesAsync(cancellationToken);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "An error occurred while processing the auto reversal for CV.");
                throw;
            }
        }

        private async Task ComputeNibit(DateOnly periodMonth, CancellationToken cancellationToken)
        {
            try
            {
                var hasAlreadyNibit = await _dbContext.FilprideMonthlyNibits
                    .AnyAsync(x =>
                        x.Month == periodMonth.Month &&
                        x.Year == periodMonth.Year,
                        cancellationToken);

                if (hasAlreadyNibit)
                {
                    throw new InvalidOperationException($"Nibit for the period {periodMonth:MMM yyyy} already exist.");
                }

                var generalLedgers = await _dbContext.FilprideGeneralLedgerBooks
                    .IgnoreQueryFilters()
                    .Include(gl => gl.Account)
                    .ThenInclude(filprideChartOfAccount => filprideChartOfAccount.ParentAccount) // Level 4
                    .Where(gl =>
                        gl.Date.Month == periodMonth.Month &&
                        gl.Date.Year == periodMonth.Year)
                    .ToListAsync(cancellationToken);

                if (generalLedgers.Any() &&
                    !_unitOfWork.FilprideCheckVoucher.IsJournalEntriesBalanced(generalLedgers))
                {
                    throw new InvalidOperationException($"GL balance mismatch. " +
                                                        $"Debit:{generalLedgers.Sum(g => g.Debit):N2}, " +
                                                        $"Credit: {generalLedgers.Sum(g => g.Credit):N2}");
                }

                var groupByLevelOne = generalLedgers
                    .OrderBy(gl => gl.Account.AccountNumber)
                    .Where(gl => gl.Account.FinancialStatementType == nameof(FinancialStatementType.PnL))
                    .GroupBy(gl =>
                    {
                        // Traverse the account hierarchy to find the top-level parent account
                        var currentAccount = gl.Account;
                        while (currentAccount.ParentAccount != null)
                        {
                            currentAccount = currentAccount.ParentAccount;
                        }
                        // Return the top-level parent account (mother account)
                        return new { currentAccount.AccountNumber, currentAccount.AccountName };
                    });

                decimal nibit = 0;
                foreach (var account in groupByLevelOne)
                {
                    var accountBalance = account.Sum(a =>
                        a.Account.NormalBalance == nameof(NormalBalance.Debit)
                            ? a.Debit - a.Credit
                            : a.Credit - a.Debit);

                    if (account.Key.AccountNumber!.StartsWith("4") || account.Key.AccountNumber!.StartsWith("601"))
                    {
                        nibit += accountBalance;
                    }
                    else
                    {
                        nibit -= accountBalance;
                    }
                }

                var nibitForThePeriod = new FilprideMonthlyNibit
                {
                    Month = periodMonth.Month,
                    Year = periodMonth.Year,
                    NetIncome = nibit,
                    PriorPeriodAdjustment = generalLedgers
                        .Where(g => g.AccountTitle.Contains("Prior Period"))
                        .Sum(g => g.Debit - g.Credit),
                };

                var beginning = await _dbContext.FilprideMonthlyNibits
                    .Where(m =>
                        m.Year < periodMonth.Year ||
                        (m.Year == periodMonth.Year && m.Month < periodMonth.Month))
                    .OrderByDescending(m => m.Year)
                    .ThenByDescending(m => m.Month)
                    .FirstOrDefaultAsync(cancellationToken);

                if (beginning != null)
                {
                    nibitForThePeriod.BeginningBalance = beginning.EndingBalance;
                }

                // Prior Period Adjustment is debit-normal contra equity, so its balance reduces retained earnings.
                nibitForThePeriod.EndingBalance = nibitForThePeriod.BeginningBalance + nibitForThePeriod.NetIncome - nibitForThePeriod.PriorPeriodAdjustment;

                await _dbContext.FilprideMonthlyNibits.AddAsync(nibitForThePeriod, cancellationToken);
                await _dbContext.SaveChangesAsync(cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "An error occurred while computing the nibit for the month.");
                throw;
            }
        }

        private async Task RecordGlPeriodBalance(DateOnly periodMonth, CancellationToken cancellationToken)
        {
            try
            {
                var periodEnd = periodMonth.AddMonths(1).AddDays(-1);

                // Get all accounts from COA for the period
                var allAccounts = await _dbContext.FilprideChartOfAccounts
                    .IgnoreQueryFilters()
                    .OrderBy(x => x.AccountNumber)
                    .ToListAsync(cancellationToken);

                if (allAccounts.Count == 0)
                {
                    _logger.LogWarning("No accounts found in COA");
                    return;
                }

                var periodStart = new DateOnly(periodMonth.Year, periodMonth.Month, 1);
                var nextPeriodStart = periodStart.AddMonths(1);

                var glGroupedByAccount = await _dbContext.FilprideGeneralLedgerBooks
                    .IgnoreQueryFilters()
                    .Where(x => x.Date >= periodStart && x.Date < nextPeriodStart)
                    .GroupBy(x => x.AccountId)
                    .Select(g => new
                    {
                        AccountId = g.Key,
                        TotalDebit = g.Sum(x => x.Debit),
                        TotalCredit = g.Sum(x => x.Credit)
                    })
                    .ToDictionaryAsync(x => x.AccountId, cancellationToken);

                var glGroupedBySubAccount = await _dbContext.FilprideGeneralLedgerBooks
                    .IgnoreQueryFilters()
                    .Where(x =>
                        x.Date >= periodStart &&
                        x.Date < nextPeriodStart &&
                        x.SubAccountId.HasValue &&
                        x.SubAccountType.HasValue)
                    .GroupBy(x => new
                    {
                        x.AccountId,
                        x.SubAccountId,
                        x.SubAccountType,
                        x.SubAccountName
                    })
                    .Select(g => new
                    {
                        g.Key.AccountId,
                        g.Key.SubAccountId,
                        g.Key.SubAccountType,
                        g.Key.SubAccountName,
                        TotalDebit = g.Sum(x => x.Debit),
                        TotalCredit = g.Sum(x => x.Credit)
                    })
                    .ToListAsync(cancellationToken);

                var accountIds = allAccounts.Select(x => x.AccountId).ToList();
                var closedAt = DateTimeHelper.GetCurrentPhilippineTime();

                // Get beginning balances for all accounts
                var beginningBalancesDict = await _dbContext.FilprideGlPeriodBalances
                    .IgnoreQueryFilters()
                    .Where(x => x.IsValid && accountIds.Contains(x.AccountId) && x.PeriodEndDate < periodEnd)
                    .GroupBy(x => x.AccountId)
                    .Select(g => new
                    {
                        AccountId = g.Key,
                        EndingBalance = g.OrderByDescending(x => x.PeriodEndDate)
                                         .Select(x => x.EndingBalance)
                                         .FirstOrDefault()
                    })
                    .ToDictionaryAsync(x => x.AccountId, x => x.EndingBalance, cancellationToken);

                var glBalances = new List<FilprideGLPeriodBalance>();

                // Process all accounts from COA
                foreach (var account in allAccounts)
                {
                    var beginningBalance = beginningBalancesDict.GetValueOrDefault(account.AccountId, 0m);

                    // Get totals from GL entries (zero if no transactions)
                    var accountTransactions = glGroupedByAccount.GetValueOrDefault(account.AccountId);
                    var totalDebit = accountTransactions?.TotalDebit ?? 0m;
                    var totalCredit = accountTransactions?.TotalCredit ?? 0m;

                    var totalBalance = account.NormalBalance == nameof(NormalBalance.Debit)
                        ? totalDebit - totalCredit
                        : totalCredit - totalDebit;

                    var endingBalance = beginningBalance + totalBalance;

                    glBalances.Add(new FilprideGLPeriodBalance
                    {
                        AccountId = account.AccountId,
                        PeriodStartDate = periodMonth,
                        PeriodEndDate = periodEnd,
                        FiscalYear = periodMonth.Year,
                        FiscalPeriod = periodMonth.Month,
                        BeginningBalance = beginningBalance,
                        DebitTotal = totalDebit,
                        CreditTotal = totalCredit,
                        EndingBalance = endingBalance,
                        IsClosed = true,
                        ClosedAt = closedAt
                    });
                }

                var subAccountBalances = new List<FilprideGLSubAccountBalance>();

                if (glGroupedBySubAccount.Any())
                {
                    var subAccountBeginningBalances = await _dbContext.FilprideGlSubAccountBalances
                        .IgnoreQueryFilters()
                        .Where(x => x.IsValid && accountIds.Contains(x.AccountId) && x.PeriodEndDate < periodEnd)
                        .ToListAsync(cancellationToken);

                    var subAccountBalancesDict = subAccountBeginningBalances
                        .GroupBy(x => new { x.AccountId, x.SubAccountId, x.SubAccountType })
                        .Select(g => new
                        {
                            Key = g.Key,
                            EndingBalance = g.OrderByDescending(x => x.PeriodEndDate)
                                             .Select(x => x.EndingBalance)
                                             .FirstOrDefault()
                        })
                        .ToDictionary(x => x.Key, x => x.EndingBalance);

                    var accountsById = allAccounts.ToDictionary(x => x.AccountId);

                    foreach (var subAccount in glGroupedBySubAccount)
                    {
                        var key = new
                        {
                            subAccount.AccountId,
                            SubAccountId = subAccount.SubAccountId!.Value,
                            SubAccountType = subAccount.SubAccountType!.Value
                        };

                        var beginningBalance = subAccountBalancesDict.GetValueOrDefault(key, 0m);

                        var totalBalance = accountsById[subAccount.AccountId].NormalBalance == nameof(NormalBalance.Debit)
                            ? subAccount.TotalDebit - subAccount.TotalCredit
                            : subAccount.TotalCredit - subAccount.TotalDebit;

                        var endingBalance = beginningBalance + totalBalance;

                        subAccountBalances.Add(new FilprideGLSubAccountBalance
                        {
                            AccountId = subAccount.AccountId,
                            SubAccountType = subAccount.SubAccountType.Value,
                            SubAccountId = subAccount.SubAccountId.Value,
                            SubAccountName = subAccount.SubAccountName!,
                            PeriodStartDate = periodMonth,
                            PeriodEndDate = periodEnd,
                            FiscalYear = periodMonth.Year,
                            FiscalPeriod = periodMonth.Month,
                            BeginningBalance = beginningBalance,
                            DebitTotal = subAccount.TotalDebit,
                            CreditTotal = subAccount.TotalCredit,
                            EndingBalance = endingBalance,
                            IsClosed = true
                        });
                    }
                }

                if (glBalances.Any())
                {
                    await _dbContext.FilprideGlPeriodBalances.AddRangeAsync(glBalances, cancellationToken);
                }

                if (subAccountBalances.Any())
                {
                    await _dbContext.FilprideGlSubAccountBalances.AddRangeAsync(subAccountBalances, cancellationToken);
                }

                await _dbContext.SaveChangesAsync(cancellationToken);

                _logger.LogInformation(
                    "Recorded GL balances for period {PeriodMonth}: {AccountCount} accounts ({ActiveCount} with transactions), {SubAccountCount} sub-accounts.",
                    periodMonth.ToString("yyyy-MM-dd"), glBalances.Count, glGroupedByAccount.Count, subAccountBalances.Count);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "An error occurred while recording the GL balance for period {PeriodMonth}.",
                    periodMonth.ToString("yyyy-MM-dd"));
                throw;
            }
        }

        private async Task ProcessAmortization(DateOnly nextPeriod, CancellationToken cancellationToken)
        {
            try
            {
                var amortizationSetting = await _dbContext.JvAmortizationSettings
                    .Include(x => x.JvHeader)
                        .ThenInclude(x => x.Details)
                    .Where(x =>
                        (x.NextRunDate == null || x.NextRunDate <= nextPeriod) &&
                        x.IsActive &&
                        x.JvHeader.PostedBy != null &&
                        x.JvHeader.Date < nextPeriod)
                    .ToListAsync(cancellationToken);

                if (amortizationSetting.Count == 0)
                {
                    return;
                }

                var newJournalVouchers = new List<FilprideJournalVoucherHeader>();

                var groupedAmortizations = amortizationSetting
                    .GroupBy(a => a.JvHeader.Type)
                    .ToList();

                foreach (var group in groupedAmortizations)
                {
                    var baseCode = await _unitOfWork.FilprideJournalVoucher
                        .GenerateCodeAsync(group.Key, cancellationToken);

                    var offset = 0;
                    foreach (var amortization in group)
                    {
                        var sourceJv = amortization.JvHeader;

                        if (sourceJv?.Details == null || sourceJv.Details.Count == 0)
                        {
                            throw new InvalidOperationException(
                                $"The source journal voucher for amortization with ID {amortization.JvId} is missing or has no details.");
                        }

                        var generatedCode = IncrementCode(baseCode, offset++);

                        var newHeader = new FilprideJournalVoucherHeader
                        {
                            Type = sourceJv.Type,
                            JournalVoucherHeaderNo = generatedCode,
                            Date = nextPeriod,
                            References = sourceJv.References,
                            CVId = sourceJv.CVId,
                            Particulars = sourceJv.Particulars,
                            CRNo = sourceJv.CRNo,
                            JVReason = sourceJv.JVReason,
                            CreatedBy = "SYSTEM GENERATED",
                            JvType = nameof(JvType.Amortization),
                            Status = nameof(JvStatus.Pending),
                            Details = sourceJv.Details.Select(detail => new FilprideJournalVoucherDetail
                            {
                                AccountNo = detail.AccountNo,
                                AccountName = detail.AccountName,
                                TransactionNo = detail.TransactionNo,
                                Debit = detail.Debit,
                                Credit = detail.Credit,
                                SubAccountType = detail.SubAccountType,
                                SubAccountId = detail.SubAccountId,
                                SubAccountName = detail.SubAccountName
                            }).ToList()
                        };

                        newJournalVouchers.Add(newHeader);
                        amortization.LastRunDate = nextPeriod;
                        if (amortization.OccurrenceRemaining > 0)
                        {
                            amortization.OccurrenceRemaining--;
                        }
                        amortization.IsActive = amortization.OccurrenceRemaining > 0;
                        amortization.NextRunDate = amortization.IsActive ? nextPeriod.AddMonths(1) : null;
                    }
                }

                await _dbContext.FilprideJournalVoucherHeaders.AddRangeAsync(newJournalVouchers, cancellationToken);
                await _dbContext.SaveChangesAsync(cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error while processing amortization for {Date}", nextPeriod);
                throw;
            }
        }

        private static string IncrementCode(string baseCode, int offset)
        {
            if (baseCode.StartsWith("JVU"))
            {
                var numericPart = baseCode.Substring(3);
                var incremented = long.Parse(numericPart) + offset;
                return "JVU" + incremented.ToString("D9");
            }
            else
            {
                var numericPart = baseCode.Substring(2);
                var incremented = long.Parse(numericPart) + offset;
                return "JV" + incremented.ToString("D10");
            }
        }

        private async Task ReverseTheJvEntries(DateOnly periodStart, CancellationToken cancellationToken)
        {
            var nextPeriod = periodStart.AddMonths(1);
            var currentDateTime = DateTimeHelper.GetCurrentPhilippineTime();
            var journalVouchers = await _dbContext.FilprideJournalVoucherHeaders
                .Include(x => x.Details)
                .Include(x => x.CheckVoucherHeader)
                .Where(x => x.PostedBy != null && x.AutoReverseNextMonth
                            && x.Date >= periodStart && x.Date < nextPeriod)
                .ToListAsync(cancellationToken)
                ?? throw new InvalidOperationException("Journal voucher auto reverse next month not found.");

            var accountTitlesDto = await _unitOfWork.FilprideJournalVoucher.GetListOfAccountTitleDto(cancellationToken);
            var ledgers = new List<FilprideGeneralLedgerBook>();

            foreach (var journalVoucherHeader in journalVouchers)
            {
                var reversalEntryStart = ledgers.Count;
                var postedDate = new DateOnly(journalVoucherHeader.Date.Year, journalVoucherHeader.Date.Month, 1)
                    .AddMonths(1);
                foreach (var detail in journalVoucherHeader.Details!)
                {
                    var account = accountTitlesDto.Find(c => c.AccountNumber == detail.AccountNo)
                                  ?? throw new ArgumentException($"Account title '{detail.AccountNo}' not found.");

                    ledgers.Add(
                        new FilprideGeneralLedgerBook
                        {
                            Date = postedDate,
                            Reference = journalVoucherHeader.JournalVoucherHeaderNo!,
                            Description = $"Reversal of {journalVoucherHeader.Particulars}",
                            AccountId = account.AccountId,
                            AccountNo = account.AccountNumber,
                            AccountTitle = account.AccountName,
                            Debit = detail.Credit,
                            Credit = detail.Debit,
                            CreatedBy = journalVoucherHeader.CreatedBy!,
                            CreatedDate = currentDateTime,
                            SubAccountType = detail.SubAccountType,
                            SubAccountId = detail.SubAccountId,
                            SubAccountName = detail.SubAccountName,
                            ModuleType = nameof(ModuleType.Journal)
                        }
                    );
                }

                if (journalVoucherHeader.CheckVoucherHeader?.SupplierId != null)
                {
                    ledgers
                        .Skip(reversalEntryStart)
                        .SetCounterparty(
                            CounterpartyType.Supplier,
                            journalVoucherHeader.CheckVoucherHeader.SupplierId,
                            journalVoucherHeader.CheckVoucherHeader.SupplierName
                                ?? journalVoucherHeader.CheckVoucherHeader.Payee);
                }

                if (!_unitOfWork.FilprideJournalVoucher.IsJournalEntriesBalanced(ledgers))
                {
                    throw new ArgumentException("Debit and Credit is not equal, check your entries.");
                }

                journalVoucherHeader.AutoReverseNextMonth = false;
            }
            await _dbContext.FilprideGeneralLedgerBooks.AddRangeAsync(ledgers, cancellationToken);
            await _dbContext.SaveChangesAsync(cancellationToken);
        }

        public async Task OpenAsync(DateOnly monthDate, string user, CancellationToken cancellationToken = default)
        {
            await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken);

            try
            {
                await _dbContext.FilprideMonthlyNibits
                    .IgnoreQueryFilters()
                     .Where(n =>
                        n.IsValid &&
                         (n.Year > monthDate.Year ||
                         (n.Year == monthDate.Year && n.Month >= monthDate.Month)))
                     .ExecuteUpdateAsync(e =>
                         e.SetProperty(d => d.IsValid, false), cancellationToken);

                await _dbContext.FilprideGlSubAccountBalances
                    .IgnoreQueryFilters()
                    .Where(s =>
                        s.IsValid &&
                        s.PeriodStartDate >= monthDate)
                    .ExecuteUpdateAsync(e =>
                        e.SetProperty(d => d.IsValid, false), cancellationToken);

                await _dbContext.FilprideGlPeriodBalances
                    .IgnoreQueryFilters()
                    .Where(s =>
                        s.IsValid &&
                        s.PeriodStartDate >= monthDate)
                    .ExecuteUpdateAsync(e =>
                        e.SetProperty(d => d.IsValid, false), cancellationToken);

                await transaction.CommitAsync(cancellationToken);

                _logger.LogInformation("Opened the period {Period}", monthDate.ToString("MMM yyy"));
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync(cancellationToken);
                _logger.LogError(ex, "An error occurred while opening the period {Period}", monthDate.ToString("MMM yyy"));
                throw;
            }
        }
    }
}
