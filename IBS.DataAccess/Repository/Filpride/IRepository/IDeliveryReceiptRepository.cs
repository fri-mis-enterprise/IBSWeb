using IBS.DataAccess.Repository.IRepository;
using IBS.DTOs;
using IBS.Models.Filpride.Integrated;
using IBS.Models.Filpride.ViewModels;
using IBS.Utility.Helpers;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace IBS.DataAccess.Repository.Filpride.IRepository
{
    public interface IDeliveryReceiptRepository: IRepository<FilprideDeliveryReceipt>
    {
        Task<string> GenerateCodeAsync(string documentType, CancellationToken cancellationToken = default);

        Task UpdateAsync(DeliveryReceiptViewModel viewModel, CancellationToken cancellationToken = default);

        Task<List<SelectListItem>> GetDeliveryReceiptListAsync(CancellationToken cancellationToken = default);

        Task<List<SelectListItem>> GetDeliveryReceiptListForSalesInvoice(int cosId, string? type, int? currentDeliveryReceiptId, CancellationToken cancellationToken = default);

        Task PostAsync(FilprideDeliveryReceipt deliveryReceipt, CancellationToken cancellationToken = default,
            List<AccountTitleDto>? accountTitlesDto = null);

        Task DeductTheVolumeToCos(int cosId, decimal drVolume, CancellationToken cancellationToken = default);

        Task UpdatePreviousAppointedSupplierAsync(FilprideDeliveryReceipt model);

        Task AssignNewPurchaseOrderAsync(FilprideDeliveryReceipt model);

        Task AutoReversalEntryForInTransit(CancellationToken cancellationToken = default);

        Task<bool> CheckIfManualDrNoExists(string manualDrNo);

        Task RecalculateDeliveryReceipts(int customerOrderSlipId,
            decimal updatedPrice,
            string userName,
            CancellationToken cancellationToken = default);

        Task CreateEntriesForUpdatingCommission(FilprideDeliveryReceipt deliveryReceipt,
            decimal difference,
            string userName,
            CancellationToken cancellationToken = default);

        Task CreateEntriesForUpdatingFreight(FilprideDeliveryReceipt deliveryReceipt,
            HaulingCharge oldCharge,
            HaulingCharge newCharge,
            int? oldHaulerId,
            string? oldHaulerName,
            string userName,
            CancellationToken cancellationToken = default);
    }
}
