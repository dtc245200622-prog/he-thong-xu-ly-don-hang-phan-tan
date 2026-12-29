using OrderSystem.Contracts.Dtos;
using OrderSystem.Infrastructure.Entities;

namespace OrderSystem.Infrastructure.Data;

public static class OrderMappingExtensions
{
    public static OrderSummaryResponse ToSummaryResponse(this Order order) => new(
        order.Id,
        order.OrderNumber,
        order.CustomerName,
        order.CustomerEmail,
        order.Status,
        order.TotalAmount,
        order.Items.Count,
        order.Items.Sum(i => i.Quantity),
        order.FailureReason,
        order.CreatedAtUtc,
        order.UpdatedAtUtc,
        order.CompletedAtUtc
    );

    public static OrderDetailResponse ToDetailResponse(this Order order) => new(
        order.Id,
        order.OrderNumber,
        order.CustomerName,
        order.CustomerEmail,
        order.Note,
        order.Status,
        order.TotalAmount,
        order.FailureReason,
        order.CreatedAtUtc,
        order.UpdatedAtUtc,
        order.CompletedAtUtc,
        order.Items
            .OrderBy(i => i.ProductName)
            .Select(i => new OrderItemResponse(
                i.Id,
                i.ProductName,
                i.Sku,
                i.Quantity,
                i.UnitPrice,
                i.LineTotal))
            .ToList(),
        order.StatusHistories
            .OrderBy(h => h.ChangedAtUtc)
            .Select(h => new OrderStatusHistoryResponse(
                h.Id,
                h.FromStatus,
                h.ToStatus,
                h.Note,
                h.ChangedBy,
                h.ChangedAtUtc))
            .ToList()
    );
}
