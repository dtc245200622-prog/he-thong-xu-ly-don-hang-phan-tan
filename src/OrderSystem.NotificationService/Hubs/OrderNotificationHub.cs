using Microsoft.AspNetCore.SignalR;

namespace OrderSystem.NotificationService.Hubs;

public sealed class OrderNotificationHub(ILogger<OrderNotificationHub> logger) : Hub
{
    public const string HubPath = "/hubs/orders";
    public const string OrderStatusChangedMethod = "OrderStatusChanged";
    public const string OrderStatusChangedForOrderMethod = "OrderStatusChangedForOrder";

    public override Task OnConnectedAsync()
    {
        logger.LogInformation("SignalR client connected: {ConnectionId}", Context.ConnectionId);
        return base.OnConnectedAsync();
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        logger.LogInformation("SignalR client disconnected: {ConnectionId}", Context.ConnectionId);
        return base.OnDisconnectedAsync(exception);
    }

    public async Task JoinOrderGroup(string orderId)
    {
        if (string.IsNullOrWhiteSpace(orderId)) return;
        var groupName = GetGroupName(orderId);
        await Groups.AddToGroupAsync(Context.ConnectionId, groupName);
        logger.LogDebug("Connection {ConnectionId} joined group {Group}.", Context.ConnectionId, groupName);
    }

    public async Task LeaveOrderGroup(string orderId)
    {
        if (string.IsNullOrWhiteSpace(orderId)) return;
        var groupName = GetGroupName(orderId);
        await Groups.RemoveFromGroupAsync(Context.ConnectionId, groupName);
        logger.LogDebug("Connection {ConnectionId} left group {Group}.", Context.ConnectionId, groupName);
    }

    public static string GetGroupName(string orderId) => $"order-{orderId.Trim().ToLowerInvariant()}";
}
