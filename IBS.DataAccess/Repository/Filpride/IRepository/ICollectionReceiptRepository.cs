using IBS.DataAccess.Repository.IRepository;
using IBS.DTOs;
using IBS.Models.Filpride.AccountsReceivable;
using IBS.Models.Filpride.Integrated;

namespace IBS.DataAccess.Repository.Filpride.IRepository
{
    public interface ICollectionReceiptRepository: IRepository<FilprideCollectionReceipt>
    {
        Task<string> GenerateCodeAsync(string type, CancellationToken cancellationToken = default);

        Task UpdateInvoice(int id, decimal paidAmount, CancellationToken cancellationToken = default);

        Task UndoSalesInvoiceChanges(FilprideCollectionReceiptDetail collectionReceiptDetail, CancellationToken cancellationToken);

        Task UndoServiceInvoiceChanges(FilprideCollectionReceiptDetail collectionReceiptDetail, CancellationToken cancellationToken);

        Task UpdateMultipleInvoice(string[] siNo, decimal[] paidAmount, CancellationToken cancellationToken = default);

        Task RemoveSIPayment(int id, decimal paidAmount, CancellationToken cancellationToken = default);

        Task RemoveSVPayment(int id, decimal paidAmount, CancellationToken cancellationToken = default);

        Task RemoveMultipleSIPayment(int[] id, decimal[] paidAmount, CancellationToken cancellationToken = default);

        Task RemoveMultipleSVPayment(int[] id, decimal[] paidAmount, CancellationToken cancellationToken = default);

        Task UpdateMultipleSV(int[] id, decimal[] paidAmount, CancellationToken cancellationToken = default);

        Task UpdateSV(int id, decimal paidAmount, CancellationToken cancellationToken = default);

        Task<bool> TryClaimForPostingAsync(int collectionReceiptId,
            string postedBy,
            DateTime postedDate,
            CancellationToken cancellationToken = default);

        Task<bool> TryClaimForCancelAsync(int collectionReceiptId,
            string canceledBy,
            DateTime canceledDate,
            string? cancellationRemarks,
            CancellationToken cancellationToken = default);

        Task<bool> TryClaimForVoidAsync(int collectionReceiptId,
            string voidedBy,
            DateTime voidedDate,
            CancellationToken cancellationToken = default);

        Task<bool> TryClaimForUnpostAsync(int collectionReceiptId,
            CancellationToken cancellationToken = default);

        Task PostAsync(FilprideCollectionReceipt collectionReceipt,
            CancellationToken cancellationToken = default,
            List<AccountTitleDto>? accountTitlesDto = null,
            bool saveChanges = true,
            DateTime? postedDateAndTime = null);

        Task ApplyClearingDateAsync(FilprideCollectionReceipt collectionReceipt,
            CancellationToken cancellationToken = default,
            List<AccountTitleDto>? accountTitlesDto = null,
            bool saveChanges = true);

        Task ApplyCostOfMoney(FilprideDeliveryReceipt deliveryReceipt,
            decimal costOfMoney,
            string currentUser,
            DateOnly depositedDate,
            CancellationToken cancellationToken = default,
            List<AccountTitleDto>? accountTitlesDto = null,
            bool saveChanges = true,
            bool checkExistingEntry = true,
            int? sourceCollectionReceiptDetailId = null);
    }
}
