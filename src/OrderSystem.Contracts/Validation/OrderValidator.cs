using System.Text;
using System.Text.Json;
using OrderSystem.Contracts;
using OrderSystem.Contracts.Dtos;

namespace OrderSystem.Contracts.Validation;

public static class OrderValidator
{
    public static List<string> Validate(CreateOrderRequest request)
    {
        var errors = new List<string>();

        if (string.IsNullOrWhiteSpace(request.CustomerName))
        {
            errors.Add("Tên khách hàng là bắt buộc.");
        }
        else if (request.CustomerName.Trim().Length > 150)
        {
            errors.Add("Tên khách hàng không được vượt quá 150 ký tự.");
        }

        if (!string.IsNullOrWhiteSpace(request.CustomerEmail) &&
            !request.CustomerEmail.Contains('@'))
        {
            errors.Add("Email khách hàng không hợp lệ.");
        }

        if (request.Items is null || request.Items.Count == 0)
        {
            errors.Add("Đơn hàng phải có ít nhất 1 sản phẩm.");
            return errors;
        }

        for (var i = 0; i < request.Items.Count; i++)
        {
            var item = request.Items[i];
            if (string.IsNullOrWhiteSpace(item.ProductName))
            {
                errors.Add($"Sản phẩm thứ {i + 1}: tên sản phẩm là bắt buộc.");
            }
            if (item.Quantity <= 0)
            {
                errors.Add($"Sản phẩm thứ {i + 1}: số lượng phải lớn hơn 0.");
            }
            if (item.UnitPrice < 0)
            {
                errors.Add($"Sản phẩm thứ {i + 1}: đơn giá không được âm.");
            }
        }

        return errors;
    }

    public static string GenerateOrderNumber(Guid orderId, DateTime utcNow)
    {
        var suffix = orderId.ToString("N")[..6].ToUpperInvariant();
        return $"ORD-{utcNow:yyyyMMdd}-{suffix}";
    }

    public static bool CanTransition(OrderStatus from, OrderStatus to)
    {
        return (from, to) switch
        {
            (OrderStatus.Pending, OrderStatus.Processing) => true,
            (OrderStatus.Processing, OrderStatus.Completed) => true,
            (OrderStatus.Processing, OrderStatus.Failed) => true,
            _ => false
        };
    }
}
