using System.Collections.Concurrent;
using OrderSystem.Contracts.Events;

namespace OrderSystem.NotificationService.Services;

public sealed class RecentNotificationStore
{
    private const int MaxEntries = 50;
    private readonly ConcurrentQueue<OrderStatusChangedEvent> _events = new();

    public void Add(OrderStatusChangedEvent evt)
    {
        _events.Enqueue(evt);
        while (_events.Count > MaxEntries && _events.TryDequeue(out _))
        {
        }
    }

    public IReadOnlyList<OrderStatusChangedEvent> GetRecent() =>
        _events.Reverse().ToList();
}
