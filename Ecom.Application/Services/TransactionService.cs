using AutoMapper;
using Ecom.Application.DTOs.Common;
using Ecom.Application.DTOs.Order;
using Ecom.Application.Services.Interfaces;
using Ecom.Application.Telegram;
using Ecom.Domain.constant;
using Ecom.Domain.Entity;
using Ecom.Infrastructure.Data;
using Ecom.Infrastructure.UnitOfWork;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using System.Linq.Expressions;

namespace Ecom.Application.Services
{
    /// <summary>
    /// Reads transactions and owns the state an operator may change by hand. Payment
    /// state itself is set only by the verified gateway flow in Ecom.Application.Payments;
    /// the guards here keep an administrative edit from claiming a payment was settled.
    /// </summary>
    public class TransactionService(
        IUnitOfWork unitOfWork,
        IMapper mapper,
        IConfiguration configuration) : ITransactionService
    {
        #region Reads

        public async Task<TransactionAdvancedDto?> GetTransactionByIdAsync(int id)
        {
            var transaction = await unitOfWork.Transactions.GetTransactionWithDetailsAsync(id);
            return transaction != null ? mapper.Map<TransactionAdvancedDto>(transaction) : null;
        }

        public async Task<TransactionAdvancedDto?> GetTransactionByReferenceAsync(string reference)
        {
            var transaction = await unitOfWork.Transactions.GetTransactionByReferenceAsync(reference);
            return transaction != null ? mapper.Map<TransactionAdvancedDto>(transaction) : null;
        }

        public async Task<PagedResult<TransactionAdvancedDto>> GetTransactionsAsync(TransactionFilterDto filter)
        {
            var query = Filter(unitOfWork.Transactions.GetTransactionsQuery(), filter);

            query = filter.SortDirection.ToLower() == "desc"
                ? query.OrderByDescending(SortExpression(filter.SortBy))
                : query.OrderBy(SortExpression(filter.SortBy));

            var totalCount = await query.CountAsync();
            var transactions = await query
                .Skip((filter.PageNumber - 1) * filter.PageSize)
                .Take(filter.PageSize)
                .ToListAsync();

            return new PagedResult<TransactionAdvancedDto>(
                mapper.Map<List<TransactionAdvancedDto>>(transactions), totalCount, filter.PageNumber, filter.PageSize);
        }

        public async Task<PagedResult<TransactionAdvancedDto>> GetTransactionsByOrderAsync(int orderId, int pageNumber = 1, int pageSize = 20)
        {
            var transactions = await unitOfWork.Transactions.GetTransactionsByOrderAsync(orderId);
            var totalCount = transactions.Count();

            var paged = transactions
                .Skip((pageNumber - 1) * pageSize)
                .Take(pageSize)
                .ToList();

            return new PagedResult<TransactionAdvancedDto>(
                mapper.Map<List<TransactionAdvancedDto>>(paged), totalCount, pageNumber, pageSize);
        }

        public async Task<TransactionAdvancedDto?> GetLatestTransactionByOrderAsync(int orderId)
        {
            var transaction = await unitOfWork.Transactions.GetLatestTransactionByOrderAsync(orderId);
            return transaction != null ? mapper.Map<TransactionAdvancedDto>(transaction) : null;
        }

        public Task<bool> HasSuccessfulTransactionAsync(int orderId) =>
            unitOfWork.Transactions.HasSuccessfulTransactionAsync(orderId);

        public async Task<List<TransactionSummaryDto>> SearchTransactionsAsync(string searchTerm, int limit = 50)
        {
            var transactions = await unitOfWork.Transactions.SearchTransactionsAsync(searchTerm, limit);
            return mapper.Map<List<TransactionSummaryDto>>(transactions);
        }

        public async Task<List<TransactionAdvancedDto>> GetTransactionsByStatusAsync(TransactionStatus status, int pageNumber = 1, int pageSize = 20)
        {
            var transactions = await unitOfWork.Transactions.GetTransactionsByStatusAsync(status, pageNumber, pageSize);
            return mapper.Map<List<TransactionAdvancedDto>>(transactions);
        }

        public async Task<List<TransactionAdvancedDto>> GetTransactionsByPaymentMethodAsync(PaymentMethod paymentMethod, int pageNumber = 1, int pageSize = 20)
        {
            var transactions = await unitOfWork.Transactions.GetTransactionsByPaymentMethodAsync(paymentMethod, pageNumber, pageSize);
            return mapper.Map<List<TransactionAdvancedDto>>(transactions);
        }

        #endregion

        #region State changes

        public async Task<TransactionAdvancedDto> UpdateTransactionAsync(TransactionUpdateDto transactionDto)
        {
            var transaction = await unitOfWork.Transactions.GetByIdAsync(transactionDto.Id)
                ?? throw new ArgumentException($"Transaction with ID {transactionDto.Id} not found.");

            EnsureAdministrativeStatusTransitionAllowed(transaction, transactionDto.Status);

            var previousStatus = transaction.Status;
            transaction.Status = transactionDto.Status;
            transaction.TransactionReference = transactionDto.TransactionReference ?? transaction.TransactionReference;
            transaction.PaymentGatewayResponse = transactionDto.PaymentGatewayResponse ?? transaction.PaymentGatewayResponse;
            transaction.Notes = transactionDto.Notes ?? transaction.Notes;
            transaction.GatewayInvoiceId = transactionDto.GatewayInvoiceId ?? transaction.GatewayInvoiceId;

            if (transactionDto.Status == TransactionStatus.Collected)
                transaction.ProcessedDate = DateTime.UtcNow;

            await SaveAsync(transaction, previousStatus);

            var updated = await unitOfWork.Transactions.GetTransactionWithDetailsAsync(transaction.Id);
            return mapper.Map<TransactionAdvancedDto>(updated);
        }

        public async Task<bool> UpdateTransactionStatusAsync(int transactionId, TransactionStatus status, string? gatewayResponse = null)
        {
            var transaction = await unitOfWork.Transactions.GetByIdAsync(transactionId);
            if (transaction == null)
                return false;

            EnsureAdministrativeStatusTransitionAllowed(transaction, status);

            var previousStatus = transaction.Status;
            transaction.Status = status;
            if (!string.IsNullOrEmpty(gatewayResponse))
                transaction.PaymentGatewayResponse = gatewayResponse;

            if (status == TransactionStatus.Collected)
                transaction.ProcessedDate = DateTime.UtcNow;

            await SaveAsync(transaction, previousStatus);
            return true;
        }

        public async Task<bool> MarkTransactionAsCompletedAsync(int transactionId, string? reference = null)
        {
            var transaction = await unitOfWork.Transactions.GetByIdAsync(transactionId);
            if (transaction == null)
                return false;
            if (transaction.PaymentMethod != PaymentMethod.Cod)
                throw new InvalidOperationException("Electronic payments can only be completed by verified gateway confirmation.");

            var previousStatus = transaction.Status;
            transaction.Status = TransactionStatus.Collected;
            transaction.ProcessedDate = DateTime.UtcNow;
            transaction.TransactionReference = reference ?? transaction.TransactionReference;

            await SaveAsync(transaction, previousStatus);
            return true;
        }

        public Task<bool> MarkTransactionAsFailedAsync(int transactionId, string reason) =>
            UpdateTransactionStatusAsync(transactionId, TransactionStatus.Failed, reason);

        public Task<bool> MarkTransactionAsPendingAsync(int transactionId) =>
            UpdateTransactionStatusAsync(transactionId, TransactionStatus.Pending);

        #endregion

        #region Export

        public async Task<byte[]> ExportTransactionsToCsvAsync(TransactionFilterDto filter) =>
            TransactionExport.Csv((await GetTransactionsAsync(filter)).Items);

        public async Task<byte[]> ExportTransactionsToExcelAsync(TransactionFilterDto filter) =>
            TransactionExport.Excel((await GetTransactionsAsync(filter)).Items);

        #endregion

        private async Task SaveAsync(Transaction transaction, TransactionStatus previousStatus)
        {
            unitOfWork.Transactions.Update(transaction);
            QueueTelegramForCollectedCashOrder(transaction, previousStatus);
            await unitOfWork.SaveChangesAsync();
        }

        private void QueueTelegramForCollectedCashOrder(Transaction transaction, TransactionStatus previousStatus)
        {
            if (previousStatus == TransactionStatus.Collected ||
                transaction.Status != TransactionStatus.Collected ||
                transaction.PaymentMethod != PaymentMethod.Cod ||
                configuration.GetValue<bool>("Telegram:Enabled") != true)
                return;

            var db = (EcomDbContext)unitOfWork.Context;
            db.OutboxMessages.Add(new OutboxMessage
            {
                Type = TelegramOrderNotificationProcessor.OutboxType,
                DeduplicationKey = $"telegram:order:{transaction.OrderId}:payment-success",
                Payload = transaction.OrderId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                NextAttemptAtUtc = DateTime.UtcNow
            });
        }

        /// <summary>
        /// Settlement is the gateway's call, never an operator's. Paid and Refunded require
        /// verified evidence, and Collected only applies to cash on delivery.
        /// </summary>
        private static void EnsureAdministrativeStatusTransitionAllowed(Transaction transaction, TransactionStatus status)
        {
            if (status == TransactionStatus.Paid)
                throw new InvalidOperationException("Paid status requires verified gateway confirmation.");
            if (status == TransactionStatus.Refunded)
                throw new InvalidOperationException("Refunded status requires verified refund confirmation.");
            if (status == TransactionStatus.Collected && transaction.PaymentMethod != PaymentMethod.Cod)
                throw new InvalidOperationException("Collected status is only valid for cash-on-delivery transactions.");
        }

        private static IQueryable<Transaction> Filter(IQueryable<Transaction> query, TransactionFilterDto filter)
        {
            if (filter.OrderId.HasValue)
                query = query.Where(t => t.OrderId == filter.OrderId.Value);

            if (!string.IsNullOrEmpty(filter.OrderNumber))
                query = query.Where(t => t.Order.OrderNumber.Contains(filter.OrderNumber));

            if (!string.IsNullOrEmpty(filter.AppUserId))
                query = query.Where(t => t.AppUserId == filter.AppUserId);

            if (filter.PaymentMethod.HasValue)
                query = query.Where(t => t.PaymentMethod == filter.PaymentMethod.Value);

            if (filter.Status.HasValue)
                query = query.Where(t => t.Status == filter.Status.Value);

            if (filter.StartDate.HasValue)
                query = query.Where(t => t.TransactionDate >= filter.StartDate.Value);

            if (filter.EndDate.HasValue)
                query = query.Where(t => t.TransactionDate <= filter.EndDate.Value);

            if (filter.MinAmount.HasValue)
                query = query.Where(t => t.Amount >= filter.MinAmount.Value);

            if (filter.MaxAmount.HasValue)
                query = query.Where(t => t.Amount <= filter.MaxAmount.Value);

            if (filter.IsRefunded.HasValue)
                query = query.Where(t => filter.IsRefunded.Value ? t.IsRefunded : !t.IsRefunded);

            return query;
        }

        private static Expression<Func<Transaction, object>> SortExpression(string sortBy) =>
            sortBy.ToLower() switch
            {
                "amount" => t => t.Amount,
                "status" => t => t.Status,
                "paymentmethod" => t => t.PaymentMethod,
                "orderid" => t => t.OrderId,
                "transactiondate" => t => t.TransactionDate,
                _ => t => t.TransactionDate
            };
    }
}
