using IBS.DataAccess.Data;
using IBS.DataAccess.Repository.IRepository;
using IBS.Models.Filpride.Books;
using IBS.Models.Filpride.MasterFile;
using IBS.Models.MasterFile;
using Microsoft.EntityFrameworkCore;
using System.Linq.Expressions;
using IBS.DTOs;
using IBS.Utility.Helpers;

namespace IBS.DataAccess.Repository
{
    public class Repository<T> : IRepository<T> where T : class
    {
        private readonly ApplicationDbContext _db;
        internal DbSet<T> dbSet;

        public Repository(ApplicationDbContext db)
        {
            _db = db;
            dbSet = _db.Set<T>();
        }

        public virtual async Task<IEnumerable<T>> GetAllAsync(Expression<Func<T, bool>>? filter, CancellationToken cancellationToken = default)
        {
            IQueryable<T> query = dbSet;
            if (filter != null)
            {
                query = query.Where(filter);
            }

            return await query.ToListAsync(cancellationToken);
        }

        public virtual async Task<T?> GetAsync(Expression<Func<T, bool>> filter, CancellationToken cancellationToken = default)
        {
            return await dbSet.Where(filter).FirstOrDefaultAsync(cancellationToken);
        }

        public virtual IQueryable<T> GetAllQuery(Expression<Func<T, bool>>? filter = null)
        {
            IQueryable<T> query = dbSet;
            if (filter != null)
            {
                query = query.Where(filter);
            }

            return query.AsNoTracking();
        }

        public async Task AddAsync(T entity, CancellationToken cancellationToken = default)
        {
            dbSet.Add(entity);
            await _db.SaveChangesAsync(cancellationToken);
        }

        public bool IsJournalEntriesBalanced(IEnumerable<FilprideGeneralLedgerBook> journals)
        {
            try
            {
                // Compare the amounts as stored (numeric(18,4)), so an entry cannot post off by a fraction of a cent.
                var totalDebit = journals.Sum(j => Math.Round(j.Debit, 4, MidpointRounding.AwayFromZero));
                var totalCredit = journals.Sum(j => Math.Round(j.Credit, 4, MidpointRounding.AwayFromZero));

                return totalDebit == totalCredit;
            }
            catch (Exception ex)
            {
                throw new ArgumentException(ex.Message);
            }
        }

        public async Task RemoveAsync(T entity, CancellationToken cancellationToken = default)
        {
            dbSet.Remove(entity);
            await _db.SaveChangesAsync(cancellationToken);
        }

        public async Task RemoveRangeAsync(IEnumerable<T> entities, CancellationToken cancellationToken = default)
        {
            dbSet.RemoveRange(entities);
            await _db.SaveChangesAsync(cancellationToken);
        }

        public async Task<ProductDto?> MapProductToDTO(string productCode, CancellationToken cancellationToken = default)
        {
            return await _db.Set<Product>()
                .Where(p => p.ProductCode == productCode)
                .Select(p => new ProductDto
                {
                    ProductId = p.ProductId,
                    ProductCode = p.ProductCode,
                    ProductName = p.ProductName
                })
                .FirstOrDefaultAsync(cancellationToken);
        }

        public async Task<SupplierDto?> MapSupplierToDTO(string supplierCode, CancellationToken cancellationToken = default)
        {
            return await _db.Set<FilprideSupplier>()
                .Where(s => s.SupplierCode == supplierCode)
                .Select(s => new SupplierDto
                {
                    SupplierId = s.SupplierId,
                    SupplierCode = s.SupplierCode!,
                    SupplierName = s.SupplierName
                })
                .FirstOrDefaultAsync(cancellationToken);
        }

        public (string AccountNo, string AccountTitle) GetSalesAccountTitle(string productCode)
        {
            return productCode switch
            {
                "PET001" => ("401010100", "Sales - Biodiesel"),
                "PET002" => ("401010200", "Sales - Econogas"),
                "PET003" => ("401010300", "Sales - Envirogas"),
                "PET006" => ("401010400", "Sales - Diesel"),
                _ => throw new ArgumentException($"Invalid product code: {productCode}"),
            };
        }

        public (string AccountNo, string AccountTitle) GetCogsAccountTitle(string productCode)
        {
            return productCode switch
            {
                "PET001" => ("501010100", "COGS - Biodiesel"),
                "PET002" => ("501010200", "COGS - Econogas"),
                "PET003" => ("501010300", "COGS - Envirogas"),
                "PET006" => ("501010400", "COGS - Diesel"),
                _ => throw new ArgumentException($"Invalid product code: {productCode}"),
            };
        }

        public (string AccountNo, string AccountTitle) GetInventoryAccountTitle(string productCode)
        {
            return productCode switch
            {
                "PET001" => ("101040100", "Inventory - Biodiesel"),
                "PET002" => ("101040200", "Inventory - Econogas"),
                "PET003" => ("101040300", "Inventory - Envirogas"),
                "PET006" => ("101040400", "Inventory - Diesel"),
                "PET007" => ("101040500", "Inventory - CME"),
                _ => throw new ArgumentException($"Invalid product code: {productCode}"),
            };
        }

        public (string AccountNo, string AccountTitle) GetFreightAccount(string productCode)
        {
            return productCode switch
            {
                "PET001" => ("502010100", "COGS - Freight - Biodiesel"),
                "PET002" => ("502010200", "COGS - Freight - Econogas"),
                "PET003" => ("502010300", "COGS - Freight - Envirogas"),
                "PET006" => ("502010400", "COGS - Freight - Diesel"),
                _ => throw new ArgumentException($"Invalid product code: {productCode}"),
            };
        }

        public (string AccountNo, string AccountTitle) GetCommissionAccount(string productCode)
        {
            return productCode switch
            {
                "PET001" => ("503010100", "COGS - Commission - Biodiesel"),
                "PET002" => ("503010200", "COGS - Commission - Econogas"),
                "PET003" => ("503010300", "COGS - Commission - Envirogas"),
                "PET006" => ("503010400", "COGS - Commission - Diesel"),
                _ => throw new ArgumentException($"Invalid product code: {productCode}"),
            };
        }

        public decimal ComputeNetOfVat(decimal grossAmount)
        {
            return DecimalRoundingHelper.ComputeNetOfVat(grossAmount);
        }

        public decimal ComputeVatAmount(decimal netOfVatAmount)
        {
            return DecimalRoundingHelper.ComputeVatAmount(netOfVatAmount);
        }

        public async Task<CustomerDto?> MapCustomerToDTO(int? customerId, string? customerCode, CancellationToken cancellationToken = default)
        {
            return await _db.Set<FilprideCustomer>()
                .Where(c => c.CustomerId == customerId || c.CustomerCode == customerCode)
                .Select(c => new CustomerDto
                {
                    CustomerId = c.CustomerId,
                    CustomerCode = c.CustomerCode!,
                    CustomerName = c.CustomerName,
                    CustomerAddress = c.CustomerAddress,
                    CustomerTin = c.CustomerTin,
                    CustomerTerms = c.CustomerTerms
                })
                .FirstOrDefaultAsync(cancellationToken);
        }

        public async Task RemoveRecords<TEntity>(Expression<Func<TEntity, bool>> predicate, CancellationToken cancellationToken = default)
       where TEntity : class
        {
            var entitySet = _db.Set<TEntity>();
            var entitiesToRemove = await entitySet.Where(predicate).ToListAsync(cancellationToken);

            if (entitiesToRemove.Any())
            {
                foreach (var entity in entitiesToRemove)
                {
                    entitySet.Remove(entity);
                }

                await _db.SaveChangesAsync(cancellationToken);
            }
        }

        public decimal ComputeEwtAmount(decimal netOfVatAmount, decimal percent)
        {
            return DecimalRoundingHelper.ComputeEwtAmount(netOfVatAmount, percent);
        }

        public decimal ComputeNetOfEwt(decimal grossAmount, decimal ewtAmount)
        {
            return DecimalRoundingHelper.ComputeNetOfEwt(grossAmount, ewtAmount);
        }

        public async Task<List<AccountTitleDto>> GetListOfAccountTitleDto(CancellationToken cancellationToken = default)
        {
            return await _db.FilprideChartOfAccounts
               .Where(coa => coa.Level == 4 || coa.Level == 5)
               .Select(coa => new AccountTitleDto
               {
                   AccountId = coa.AccountId,
                   AccountNumber = coa.AccountNumber!,
                   AccountName = coa.AccountName
               })
               .ToListAsync(cancellationToken);
        }

        public async Task<DateOnly> ComputeDueDateAsync(string terms, DateOnly transactionDate, CancellationToken cancellationToken = default)
        {
            var getTerms = await _db.FilprideTerms
                .FirstOrDefaultAsync(x => x.TermsCode == terms, cancellationToken);

            if (getTerms == null)
            {
                throw new ArgumentException("No terms found.");
            }

            DateOnly dueDate = default;

            dueDate =  transactionDate.AddMonths(getTerms.NumberOfMonths).AddDays(getTerms.NumberOfDays);

            if (!terms.Contains('M'))
            {
                return dueDate;
            }

            dueDate =  dueDate.AddDays(-transactionDate.Day);

            return dueDate;
        }
    }
}
