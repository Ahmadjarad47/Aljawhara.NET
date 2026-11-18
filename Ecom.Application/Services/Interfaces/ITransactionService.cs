using Ecom.Application.DTOs.Common;
using Ecom.Application.DTOs.Order;
using Ecom.Domain.constant;

namespace Ecom.Application.Services.Interfaces
{
    /// <summary>
    /// Transaction reads and the state an operator may change by hand.
    /// Reporting lives in <see cref="ITransactionAnalyticsService"/>; creating and settling
    /// payments belongs to the verified flow in Ecom.Application.Payments.
    /// </summary>
    public interface ITransactionService
    {
        // Reads
        Task<TransactionAdvancedDto?> GetTransactionByIdAsync(int id);
        Task<TransactionAdvancedDto?> GetTransactionByReferenceAsync(string reference);
        Task<PagedResult<TransactionAdvancedDto>> GetTransactionsAsync(TransactionFilterDto filter);
        Task<PagedResult<TransactionAdvancedDto>> GetTransactionsByOrderAsync(int orderId, int pageNumber = 1, int pageSize = 20);
        Task<TransactionAdvancedDto?> GetLatestTransactionByOrderAsync(int orderId);
        Task<bool> HasSuccessfulTransactionAsync(int orderId);
        Task<List<TransactionSummaryDto>> SearchTransactionsAsync(string searchTerm, int limit = 50);
        Task<List<TransactionAdvancedDto>> GetTransactionsByStatusAsync(TransactionStatus status, int pageNumber = 1, int pageSize = 20);
        Task<List<TransactionAdvancedDto>> GetTransactionsByPaymentMethodAsync(PaymentMethod paymentMethod, int pageNumber = 1, int pageSize = 20);

        // State changes
        Task<TransactionAdvancedDto> UpdateTransactionAsync(TransactionUpdateDto transactionDto);
        Task<bool> UpdateTransactionStatusAsync(int transactionId, TransactionStatus status, string? gatewayResponse = null);
        Task<bool> MarkTransactionAsCompletedAsync(int transactionId, string? reference = null);
        Task<bool> MarkTransactionAsFailedAsync(int transactionId, string reason);
        Task<bool> MarkTransactionAsPendingAsync(int transactionId);

        // Export
        Task<byte[]> ExportTransactionsToCsvAsync(TransactionFilterDto filter);
        Task<byte[]> ExportTransactionsToExcelAsync(TransactionFilterDto filter);
    }
}
