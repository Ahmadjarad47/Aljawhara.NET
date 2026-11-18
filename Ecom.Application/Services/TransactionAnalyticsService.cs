using AutoMapper;
using Ecom.Application.DTOs.Order;
using Ecom.Application.Services.Interfaces;
using Ecom.Domain.constant;
using Ecom.Domain.Entity;
using Ecom.Infrastructure.UnitOfWork;
using Microsoft.EntityFrameworkCore;

namespace Ecom.Application.Services
{
    public class TransactionAnalyticsService(IUnitOfWork unitOfWork, IMapper mapper) : ITransactionAnalyticsService
    {
        public async Task<TransactionAnalyticsDto> GetTransactionAnalyticsAsync(DateTime? startDate = null, DateTime? endDate = null)
        {
            var transactions = await InDateRange(startDate, endDate).ToListAsync();
            var analytics = Summarize(transactions);

            analytics.TransactionsByStatus = transactions
                .GroupBy(t => t.Status)
                .ToDictionary(g => g.Key.ToString(), g => g.Count());

            analytics.AmountByPaymentMethod = transactions
                .GroupBy(t => t.PaymentMethod)
                .ToDictionary(g => g.Key.ToString(), g => g.Sum(t => t.Amount));

            analytics.CountByPaymentMethod = transactions
                .GroupBy(t => t.PaymentMethod)
                .ToDictionary(g => g.Key.ToString(), g => g.Count());

            var start = startDate ?? DateTime.UtcNow.AddDays(-30);
            var end = endDate ?? DateTime.UtcNow;
            analytics.DailyTrends = await GetTransactionTrendsAsync(start, end, "daily");
            analytics.MonthlyTrends = await GetTransactionTrendsAsync(start, end, "monthly");

            return analytics;
        }

        public async Task<TransactionAnalyticsDto> GetTransactionAnalyticsByOrderAsync(int orderId)
        {
            var transactions = await unitOfWork.Transactions.GetTransactionsByOrderAsync(orderId);
            return Summarize(transactions.ToList());
        }

        public async Task<Dictionary<PaymentMethod, decimal>> GetRevenueByPaymentMethodAsync(DateTime? startDate = null, DateTime? endDate = null)
        {
            var transactions = await InDateRange(startDate, endDate)
                .Where(t => t.Status == TransactionStatus.Paid)
                .ToListAsync();

            return transactions
                .GroupBy(t => t.PaymentMethod)
                .ToDictionary(g => g.Key, g => g.Sum(t => t.Amount));
        }

        public async Task<List<TransactionTrendDto>> GetTransactionTrendsAsync(DateTime startDate, DateTime endDate, string period = "daily")
        {
            var transactions = await unitOfWork.Transactions.GetTransactionsQuery()
                .Where(t => t.TransactionDate >= startDate && t.TransactionDate <= endDate)
                .ToListAsync();

            return period.ToLower() == "daily"
                ? Trend(transactions, t => t.TransactionDate.Date.ToString("yyyy-MM-dd"))
                : Trend(transactions, t => $"{t.TransactionDate.Year}-{t.TransactionDate.Month:D2}");
        }

        public async Task<List<TransactionAdvancedDto>> GetRefundedTransactionsAsync(DateTime? startDate = null, DateTime? endDate = null)
        {
            var transactions = await RefundedInDateRange(startDate, endDate).ToListAsync();
            return mapper.Map<List<TransactionAdvancedDto>>(transactions);
        }

        public Task<decimal> GetTotalRefundedAmountAsync(DateTime? startDate = null, DateTime? endDate = null) =>
            RefundedInDateRange(startDate, endDate).SumAsync(t => t.RefundAmount ?? 0);

        public Task<bool> CanRefundTransactionAsync(int transactionId) => Task.FromResult(false);

        private IQueryable<Transaction> InDateRange(DateTime? startDate, DateTime? endDate)
        {
            var query = unitOfWork.Transactions.GetTransactionsQuery();

            if (startDate.HasValue)
                query = query.Where(t => t.TransactionDate >= startDate.Value);

            if (endDate.HasValue)
                query = query.Where(t => t.TransactionDate <= endDate.Value);

            return query;
        }

        /// <summary>Refunds are filtered on the refund date, not the original transaction date.</summary>
        private IQueryable<Transaction> RefundedInDateRange(DateTime? startDate, DateTime? endDate)
        {
            var query = unitOfWork.Transactions.GetTransactionsQuery().Where(t => t.IsRefunded);

            if (startDate.HasValue)
                query = query.Where(t => t.RefundDate >= startDate.Value);

            if (endDate.HasValue)
                query = query.Where(t => t.RefundDate <= endDate.Value);

            return query;
        }

        private static TransactionAnalyticsDto Summarize(List<Transaction> transactions)
        {
            var refunded = transactions.Where(t => t.IsRefunded).Sum(t => t.RefundAmount ?? 0);
            var total = transactions.Sum(t => t.Amount);

            return new TransactionAnalyticsDto
            {
                TotalTransactions = transactions.Count,
                TotalAmount = total,
                AverageTransactionAmount = transactions.Any() ? transactions.Average(t => t.Amount) : 0,
                SuccessfulTransactions = transactions.Count(t => t.Status == TransactionStatus.Paid),
                FailedTransactions = transactions.Count(t => t.Status == TransactionStatus.Failed),
                PendingTransactions = transactions.Count(t => t.Status == TransactionStatus.Pending),
                RefundedAmount = refunded,
                NetAmount = total - refunded
            };
        }

        private static List<TransactionTrendDto> Trend(List<Transaction> transactions, Func<Transaction, string> period) =>
            transactions
                .GroupBy(period)
                .Select(g => new TransactionTrendDto
                {
                    Period = g.Key,
                    TransactionCount = g.Count(),
                    TotalAmount = g.Sum(t => t.Amount),
                    AverageAmount = g.Average(t => t.Amount)
                })
                .OrderBy(t => t.Period)
                .ToList();
    }
}
