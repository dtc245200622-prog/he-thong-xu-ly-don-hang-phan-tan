using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using OrderSystem.Contracts;
using OrderSystem.Contracts.Events;
using OrderSystem.Contracts.Messaging;
using OrderSystem.Contracts.Validation;
using OrderSystem.Infrastructure.Data;
using OrderSystem.Infrastructure.Entities;

namespace OrderSystem.OrderWorker;

public sealed class OrderProcessor(
    OrderDbContext db,
    IOptions<OrderProcessingOptions> options,
    ILogger<OrderProcessor> logger)
{
    private static readonly string[] FailureKeywords = ["FAIL", "OUT_OF_STOCK", "HET_HANG", "HẾT HÀNG"];
    private readonly OrderProcessingOptions _options = options.Value;

    public async Task ProcessAsync(OrderCreatedEvent orderEvent, CancellationToken cancellationToken)
    {
        var order = await db.Orders
            .Include(o => o.Items)
            .FirstOrDefaultAsync(o => o.Id == orderEvent.OrderId, cancellationToken);

        if (order is null)
        {
            throw new InvalidOperationException(
                $"Order '{orderEvent.OrderId}' ({orderEvent.OrderNumber}) was not found in database yet.");
        }

        // Idempotency guard: already in a terminal state
        if (order.Status is OrderStatus.Completed or OrderStatus.Failed)
        {
            logger.LogInformation(
                "Skipping order {OrderNumber} ({OrderId}) because it is already in terminal state '{Status}'.",
                order.OrderNumber, order.Id, order.Status);
            return;
        }

        var correlationId = string.IsNullOrWhiteSpace(orderEvent.CorrelationId)
            ? orderEvent.EventId.ToString("N")[..12]
            : orderEvent.CorrelationId;

        using var scope = logger.BeginScope("CorrelationId={CorrelationId}", correlationId);

        // Step 1: Pending -> Processing
        if (OrderValidator.CanTransition(order.Status, OrderStatus.Processing))
        {
            await TransitionOrderAsync(
                order,
                OrderStatus.Processing,
                message: $"Đơn hàng {order.OrderNumber} đang được Worker kiểm tra tồn kho và xử lý.",
                failureReason: null,
                correlationId: correlationId,
                cancellationToken);
        }

        // Simulate asynchronous fulfillment/payment processing
        if (_options.ProcessingDelayMs > 0)
        {
            await Task.Delay(_options.ProcessingDelayMs, cancellationToken);
        }

        // Step 2: Evaluate business rules -> Completed or Failed
        var failureReason = EvaluateFailureReason(order);
        if (failureReason is not null)
        {
            await TransitionOrderAsync(
                order,
                OrderStatus.Failed,
                message: $"Xử lý đơn hàng {order.OrderNumber} thất bại: {failureReason}",
                failureReason: failureReason,
                correlationId: correlationId,
                cancellationToken);

            logger.LogWarning(
                "Order {OrderNumber} ({OrderId}) FAILED. Reason: {Reason}",
                order.OrderNumber, order.Id, failureReason);
            return;
        }

        await TransitionOrderAsync(
            order,
            OrderStatus.Completed,
            message: $"Đơn hàng {order.OrderNumber} đã được xử lý hoàn tất.",
            failureReason: null,
            correlationId: correlationId,
            cancellationToken);

        logger.LogInformation(
            "Order {OrderNumber} ({OrderId}) COMPLETED successfully.",
            order.OrderNumber, order.Id);
    }

    private string? EvaluateFailureReason(Order order)
    {
        if (!string.IsNullOrWhiteSpace(order.CustomerEmail) &&
            order.CustomerEmail.Trim().EndsWith("@fail.test", StringComparison.OrdinalIgnoreCase))
        {
            return "Thanh toán bị từ chối bởi cổng thanh toán (mô phỏng qua @fail.test).";
        }

        var overLimitItem = order.Items.FirstOrDefault(i => i.Quantity > _options.MaxQuantityPerItem);
        if (overLimitItem is not null)
        {
            return $"Sản phẩm '{overLimitItem.ProductName}' vượt quá tồn kho khả dụng (SL: {overLimitItem.Quantity} > {_options.MaxQuantityPerItem}).";
        }

        var failingItem = order.Items.FirstOrDefault(i =>
            FailureKeywords.Any(k => i.ProductName.Contains(k, StringComparison.OrdinalIgnoreCase)));
        if (failingItem is not null)
        {
            return $"Sản phẩm '{failingItem.ProductName}' hiện đã hết hàng hoặc lỗi xử lý.";
        }

        if (_options.RandomFailureRate > 0 && Random.Shared.NextDouble() < _options.RandomFailureRate)
        {
            return "Lỗi gián đoạn tạm thời từ đối tác vận chuyển/thanh toán (mô phỏng ngẫu nhiên).";
        }

        return null;
    }

    private async Task TransitionOrderAsync(
        Order order,
        OrderStatus newStatus,
        string message,
        string? failureReason,
        string correlationId,
        CancellationToken cancellationToken)
    {
        var previousStatus = order.Status;
        var now = DateTime.UtcNow;

        order.Status = newStatus;
        order.UpdatedAtUtc = now;
        order.FailureReason = failureReason;
        if (newStatus is OrderStatus.Completed or OrderStatus.Failed)
        {
            order.CompletedAtUtc = now;
        }

        var history = new OrderStatusHistory
        {
            Id = Guid.NewGuid(),
            OrderId = order.Id,
            FromStatus = previousStatus,
            ToStatus = newStatus,
            Note = message,
            ChangedBy = "OrderWorker",
            ChangedAtUtc = now
        };

        var statusEvent = new OrderStatusChangedEvent(
            EventId: Guid.NewGuid(),
            OrderId: order.Id,
            OrderNumber: order.OrderNumber,
            CustomerName: order.CustomerName,
            PreviousStatus: previousStatus,
            NewStatus: newStatus,
            Message: message,
            FailureReason: failureReason,
            ChangedAtUtc: now,
            CorrelationId: correlationId
        );

        var outboxMessage = new OutboxMessage
        {
            Id = statusEvent.EventId,
            SourceService = "OrderWorker",
            EventType = nameof(OrderStatusChangedEvent),
            RoutingKey = RabbitMqTopology.OrderStatusChangedRoutingKey,
            Payload = JsonSerializer.Serialize(statusEvent, JsonDefaults.SerializerOptions),
            CreatedAtUtc = now
        };

        db.OrderStatusHistories.Add(history);
        db.OutboxMessages.Add(outboxMessage);
        await db.SaveChangesAsync(cancellationToken);

        logger.LogInformation(
            "Order {OrderNumber} transitioned {FromStatus} -> {ToStatus}. Queued event {EventId}.",
            order.OrderNumber, previousStatus, newStatus, statusEvent.EventId);
    }
}
