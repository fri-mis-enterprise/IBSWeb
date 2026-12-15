using IBS.DataAccess.Data;
using IBS.DataAccess.Repository.Filpride.IRepository;
using IBS.Models.Filpride.MasterFile;
using IBS.Utility.Helpers;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using System.Linq.Expressions;

namespace IBS.DataAccess.Repository.Filpride
{
    public class ChartOfAccountRepository : Repository<FilprideChartOfAccount>, IChartOfAccountRepository
    {
        private readonly ApplicationDbContext _db;

        public ChartOfAccountRepository(ApplicationDbContext db) : base(db)
        {
            _db = db;
        }

        public async Task<FilprideChartOfAccount> GenerateAccount(FilprideChartOfAccount model, string thirdLevel, CancellationToken cancellationToken = default)
        {
            var existingCoa = await _db.FilprideChartOfAccounts
                .FirstOrDefaultAsync(coa => coa.AccountNumber == thirdLevel, cancellationToken)
                              ?? throw new InvalidOperationException($"Chart of account with number '{thirdLevel}' not found.");

            model.AccountType = existingCoa.AccountType;
            model.NormalBalance = existingCoa.NormalBalance;
            model.Level = existingCoa.Level + 1;
            model.ParentAccountId = existingCoa.AccountId;
            model.AccountNumber = await GenerateNumberAsync(model.ParentAccountId, thirdLevel, cancellationToken);

            return model;
        }

        public async Task<List<SelectListItem>> GetMainAccount(CancellationToken cancellationToken = default)
        {
            return await _db.FilprideChartOfAccounts
                .OrderBy(c => c.AccountNumber)
                .Where(c => c.Level == 1)
                .Select(c => new SelectListItem
                {
                    Value = c.AccountNumber,
                    Text = c.AccountNumber + " " + c.AccountName
                })
                .ToListAsync(cancellationToken);
        }

        public async Task<List<SelectListItem>> GetMemberAccount(string parentAcc, CancellationToken cancellationToken = default)
        {
            return await _db.FilprideChartOfAccounts
                .OrderBy(c => c.AccountNumber)
                //.Where(c => c.Parent == parentAcc)
                .Select(c => new SelectListItem
                {
                    Value = c.AccountNumber,
                    Text = c.AccountNumber + " " + c.AccountName
                })
                .ToListAsync(cancellationToken);
        }

        public async Task UpdateAsync(FilprideChartOfAccount model, CancellationToken cancellationToken = default)
        {
            var existingAccount = await _db.FilprideChartOfAccounts
                .FirstOrDefaultAsync(x => x.AccountId == model.AccountId, cancellationToken)
                                  ?? throw new InvalidOperationException($"Account with id '{model.AccountId}' not found.");

            existingAccount.AccountName = model.AccountName;

            if (_db.ChangeTracker.HasChanges())
            {
                existingAccount.EditedBy = model.EditedBy;
                existingAccount.EditedDate = DateTimeHelper.GetCurrentPhilippineTime();
                await _db.SaveChangesAsync(cancellationToken);
            }
            else
            {
                throw new InvalidOperationException("No data changes!");
            }
        }

        private async Task<string> GenerateNumberAsync(int? parentId, string thirdLevel, CancellationToken cancellationToken = default)
        {
            var lastAccount = await _db.FilprideChartOfAccounts
                .OrderByDescending(c => c.AccountNumber!.Length)
                .ThenByDescending(c => c.AccountNumber)
                .FirstOrDefaultAsync(coa => coa.ParentAccountId == parentId, cancellationToken);

            if (lastAccount == null)
            {
                return thirdLevel + "01";
            }

            var accountNo = long.Parse(lastAccount.AccountNumber!);
            var generatedNo = accountNo + 1;

            return generatedNo.ToString();
        }

        public override async Task<FilprideChartOfAccount?> GetAsync(Expression<Func<FilprideChartOfAccount, bool>> filter, CancellationToken cancellationToken = default)
        {
            return await dbSet.Where(filter)
                .Include(c => c.Children)
                .FirstOrDefaultAsync(cancellationToken);
        }

        public override async Task<IEnumerable<FilprideChartOfAccount>> GetAllAsync(Expression<Func<FilprideChartOfAccount, bool>>? filter, CancellationToken cancellationToken = default)
        {
            IQueryable<FilprideChartOfAccount> query = dbSet
                .Include(c => c.Children);

            if (filter != null)
            {
                query = query.Where(filter);
            }

            return await query.ToListAsync(cancellationToken);
        }

        public override IQueryable<FilprideChartOfAccount> GetAllQuery(Expression<Func<FilprideChartOfAccount, bool>>? filter = null)
        {
            IQueryable<FilprideChartOfAccount> query = dbSet
                .Include(c => c.Children)
                .AsSplitQuery()
                .AsNoTracking();

            if (filter != null)
            {
                query = query.Where(filter);
            }

            return query;
        }

        public async Task<FilprideChartOfAccount?> GetAsyncIgnoreQueryFilters(Expression<Func<FilprideChartOfAccount, bool>> filter, CancellationToken cancellationToken = default)
        {
            return await dbSet
                .IgnoreQueryFilters()
                .Where(filter)
                .Include(c => c.Children)
                .FirstOrDefaultAsync(cancellationToken);
        }

        public async Task<IEnumerable<FilprideChartOfAccount>> GetAllAsyncIgnoreQueryFilters(Expression<Func<FilprideChartOfAccount, bool>>? filter = null, CancellationToken cancellationToken = default)
        {
            IQueryable<FilprideChartOfAccount> query = dbSet
                .IgnoreQueryFilters()
                .Include(c => c.ParentAccount)
                .Include(c => c.Children);

            if (filter != null)
            {
                query = query.Where(filter);
            }

            return await query.ToListAsync(cancellationToken);
        }

        public IQueryable<FilprideChartOfAccount> GetAllQueryIgnoreQueryFilters(Expression<Func<FilprideChartOfAccount, bool>>? filter = null)
        {
            IQueryable<FilprideChartOfAccount> query = dbSet
                .IgnoreQueryFilters()
                .Include(c => c.Children)
                .AsSplitQuery()
                .AsNoTracking();

            if (filter != null)
            {
                query = query.Where(filter);
            }

            return query;
        }
    }
}
