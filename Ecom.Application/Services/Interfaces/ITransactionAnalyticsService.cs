using Ecom.Application.DTOs.Order;
using Ecom.Domain.constant;

namespace Ecom.Application.Services.Interfaces
{
    /// <summary>
    /// Read-only reporting over transactions: totals, trends and refund figures.
    /// Separate from <see cref="ITransactionService"/>, which owns transaction state.
    /// </summary>
    public interface ITransactionAnalyticsService
    {
        Task<TransactionAnalyticsDto> GetTransactionAnalyticsAsync(DateTime? startDate = null, DateTime? endDate = null);
        Task<TransactionAnalyticsDto> GetTransactionAnalyticsByOrderAsync(int orderId);
        Task<Dictionary<PaymentMethod, decimal>> GetRevenueByPaymentMethodAsync(DateTime? startDate = null, DateTime? endDate = null);
        Task<List<TransactionTrendDto>> GetTransactionTrendsAsync(DateTime startDate, DateTime endDate, string period = "daily");

        Task<List<TransactionAdvancedDto>> GetRefundedTransactionsAsync(DateTime? startDate = null, DateTime? endDate = null);
        Task<decimal> GetTotalRefundedAmountAsync(DateTime? startDate = null, DateTime? endDate = null);
        Task<bool> CanRefundTransactionAsync(int transactionId);
    }
}
