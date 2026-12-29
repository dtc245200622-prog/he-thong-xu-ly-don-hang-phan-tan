using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR.Client;
using OrderSystem.Contracts;
using OrderSystem.Contracts.Dtos;
using OrderSystem.Contracts.Events;
using OrderSystem.Contracts.Validation;

var passed = 0;
var failed = 0;

void Assert(bool condition, string name)
{
    if (condition)
    {
        passed++;
        Console.WriteLine($"[PASS] {name}");
    }
    else
    {
        failed++;
        Console.Error.WriteLine($"[FAIL] {name}");
    }
}

// 1. Unit checks for validation & state machine
{
    var validReq = new CreateOrderRequest
    {
        CustomerName = "Nguyễn Văn An",
        CustomerEmail = "an@example.com",
        Items = [new CreateOrderItemRequest { ProductName = "Bàn phím", Quantity = 2, UnitPrice = 500000 }]
    };
    Assert(OrderValidator.Validate(validReq).Count == 0, "OrderValidator accepts valid order");

    var emptyReq = new CreateOrderRequest { CustomerName = "", Items = [] };
    var errors = OrderValidator.Validate(emptyReq);
    Assert(errors.Count >= 2, "OrderValidator rejects missing customer and empty items");

    var invalidItemReq = new CreateOrderRequest
    {
        CustomerName = "Test",
        CustomerEmail = "not-an-email",
        Items = [new CreateOrderItemRequest { ProductName = "", Quantity = 0, UnitPrice = -5 }]
    };
    Assert(OrderValidator.Validate(invalidItemReq).Count == 4, "OrderValidator catches invalid email, name, qty, price");

    Assert(OrderValidator.CanTransition(OrderStatus.Pending, OrderStatus.Processing), "State transition Pending -> Processing allowed");
    Assert(OrderValidator.CanTransition(OrderStatus.Processing, OrderStatus.Completed), "State transition Processing -> Completed allowed");
    Assert(OrderValidator.CanTransition(OrderStatus.Processing, OrderStatus.Failed), "State transition Processing -> Failed allowed");
    Assert(!OrderValidator.CanTransition(OrderStatus.Pending, OrderStatus.Completed), "State transition Pending -> Completed blocked");
    Assert(!OrderValidator.CanTransition(OrderStatus.Completed, OrderStatus.Processing), "State transition Completed -> Processing blocked");
    Assert(!OrderValidator.CanTransition(OrderStatus.Failed, OrderStatus.Completed), "State transition Failed -> Completed blocked");

    var orderId = Guid.NewGuid();
    var num = OrderValidator.GenerateOrderNumber(orderId, new DateTime(2026, 12, 26, 0, 0, 0, DateTimeKind.Utc));
    Assert(num.StartsWith("ORD-20261226-") && num.Length == 19, $"Order number format valid ({num})");

    var evt = new OrderStatusChangedEvent(
        Guid.NewGuid(), orderId, num, "An", OrderStatus.Pending, OrderStatus.Processing, "Processing", null, DateTime.UtcNow, "corr-test-001");
    var json = JsonSerializer.Serialize(evt, JsonDefaults.SerializerOptions);
    var roundTrip = JsonSerializer.Deserialize<OrderStatusChangedEvent>(json, JsonDefaults.SerializerOptions);
    Assert(roundTrip is not null && roundTrip.NewStatus == OrderStatus.Processing && json.Contains("\"Processing\""),
        "OrderStatusChangedEvent JSON round-trip uses camelCase & string enum");
    Assert(roundTrip?.CorrelationId == "corr-test-001",
        "OrderStatusChangedEvent preserves CorrelationId across serialization");
}

// 2. Optional live E2E test (--e2e)
if (args.Contains("--e2e"))
{
    var apiUrl = Environment.GetEnvironmentVariable("ORDER_API_URL") ?? "http://localhost:5001";
    var notifyUrl = Environment.GetEnvironmentVariable("NOTIFICATION_SERVICE_URL") ?? "http://localhost:5002";

    Console.WriteLine($"\nRunning E2E test against API={apiUrl}, Notification={notifyUrl}...");

    var receivedEvents = new List<OrderStatusChangedEvent>();
    var tcsCompleted = new TaskCompletionSource<OrderStatusChangedEvent>();
    Guid? targetOrderId = null;

    await using var connection = new HubConnectionBuilder()
        .WithUrl($"{notifyUrl}/hubs/orders")
        .Build();

    connection.On<OrderStatusChangedEvent>("OrderStatusChanged", evt =>
    {
        if (targetOrderId.HasValue && evt.OrderId == targetOrderId.Value)
        {
            receivedEvents.Add(evt);
            Console.WriteLine($"  [SignalR] {evt.OrderNumber}: {evt.PreviousStatus} -> {evt.NewStatus} ({evt.Message})");
            if (evt.NewStatus is OrderStatus.Completed or OrderStatus.Failed)
            {
                tcsCompleted.TrySetResult(evt);
            }
        }
    });

    await connection.StartAsync();

    using var http = new HttpClient { BaseAddress = new Uri(apiUrl) };
    var response = await http.PostAsJsonAsync("/orders", new CreateOrderRequest
    {
        CustomerName = "Smoke Test User",
        CustomerEmail = "smoke@example.com",
        Items = [new CreateOrderItemRequest { ProductName = "Sản phẩm test E2E", Quantity = 1, UnitPrice = 100000 }]
    });

    Assert(response.IsSuccessStatusCode, "POST /orders succeeded");
    var created = await response.Content.ReadFromJsonAsync<OrderDetailResponse>(JsonDefaults.SerializerOptions);
    targetOrderId = created?.Id;
    Assert(created is not null && created.Status == OrderStatus.Pending, "Created order starts in Pending status");

    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
    cts.Token.Register(() => tcsCompleted.TrySetCanceled());

    var finalEvent = await tcsCompleted.Task;
    Assert(receivedEvents.Any(e => e.NewStatus == OrderStatus.Processing), "Received SignalR Processing event");
    Assert(finalEvent.NewStatus == OrderStatus.Completed, "Received SignalR Completed event");

    var detail = await http.GetFromJsonAsync<OrderDetailResponse>($"/orders/{targetOrderId}", JsonDefaults.SerializerOptions);
    Assert(detail is not null && detail.Status == OrderStatus.Completed && detail.StatusHistories.Count == 3,
        "GET /orders/{id} shows Completed with 3 history records");
}

Console.WriteLine($"\nSummary: {passed} passed, {failed} failed.");
return failed == 0 ? 0 : 1;
