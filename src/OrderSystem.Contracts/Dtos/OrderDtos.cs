namespace OrderSystem.Contracts.Dtos;

public sealed class CreateOrderRequest
{
    public string CustomerName { get; set; } = string.Empty;
    public string? CustomerEmail { get; set; }
    public string? Note { get; set; }
    public List<CreateOrderItemRequest> Items { get; set; } = [];
}

public sealed class CreateOrderItemRequest
{
    public string ProductName { get; set; } = string.Empty;
    public string? Sku { get; set; }
    public int Quantity { get; set; }
    public decimal UnitPrice { get; set; }
}

public sealed record OrderSummaryResponse(
    Guid Id,
    string OrderNumber,
    string CustomerName,
    string? CustomerEmail,
    OrderStatus Status,
    decimal TotalAmount,
    int ItemCount,
    int TotalQuantity,
    string? FailureReason,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc,
    DateTime? CompletedAtUtc
);

public sealed record OrderItemResponse(
    Guid Id,
    string ProductName,
    string? Sku,
    int Quantity,
    decimal UnitPrice,
    decimal LineTotal
);

public sealed record OrderStatusHistoryResponse(
    Guid Id,
    OrderStatus? FromStatus,
    OrderStatus ToStatus,
    string Note,
    string ChangedBy,
    DateTime ChangedAtUtc
);

public sealed record OrderDetailResponse(
    Guid Id,
    string OrderNumber,
    string CustomerName,
    string? CustomerEmail,
    string? Note,
    OrderStatus Status,
    decimal TotalAmount,
    string? FailureReason,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc,
    DateTime? CompletedAtUtc,
    IReadOnlyList<OrderItemResponse> Items,
    IReadOnlyList<OrderStatusHistoryResponse> StatusHistories
);

public sealed record PagedResult<T>(
    IReadOnlyList<T> Items,
    int TotalCount,
    int Page,
    int PageSize
);

public sealed record OrderStatsResponse(
    int TotalOrders,
    int PendingCount,
    int ProcessingCount,
    int CompletedCount,
    int FailedCount,
    decimal TotalCompletedRevenue
);
