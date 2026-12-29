using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using OrderSystem.Contracts;
using OrderSystem.Contracts.Dtos;
using OrderSystem.Contracts.Events;
using OrderSystem.Contracts.Messaging;
using OrderSystem.Contracts.Validation;
using OrderSystem.Infrastructure.Data;
using OrderSystem.Infrastructure.Entities;
using OrderSystem.Infrastructure.Outbox;

var builder = WebApplication.CreateBuilder(args);

builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
});

builder.Services.AddOpenApi();

builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
    {
        var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>();
        if (allowedOrigins is { Length: > 0 })
        {
            policy.WithOrigins(allowedOrigins)
                  .AllowAnyHeader()
                  .AllowAnyMethod()
                  .AllowCredentials();
        }
        else
        {
            policy.AllowAnyOrigin()
                  .AllowAnyHeader()
                  .AllowAnyMethod();
        }
    });
});

var connectionString = builder.Configuration.GetConnectionString("OrderDb")
    ?? throw new InvalidOperationException("Connection string 'OrderDb' is missing.");

builder.Services.AddDbContext<OrderDbContext>(options =>
    options.UseSqlServer(connectionString, sql =>
        sql.EnableRetryOnFailure(maxRetryCount: 5, maxRetryDelay: TimeSpan.FromSeconds(10), errorNumbersToAdd: null)));

builder.Services.Configure<RabbitMqOptions>(builder.Configuration.GetSection(RabbitMqOptions.SectionName));
builder.Services.AddSingleton<RabbitMqConnectionProvider>();

builder.Services.Configure<OutboxOptions>(options =>
{
    builder.Configuration.GetSection(OutboxOptions.SectionName).Bind(options);
    options.SourceService = "OrderApi";
});
builder.Services.AddHostedService<OutboxPublisherWorker>();

var app = builder.Build();

app.UseCors();
app.Use(async (context, next) =>
{
    var correlationId = context.Request.Headers.TryGetValue(RabbitMqTopology.CorrelationIdHeader, out var incoming)
        && !string.IsNullOrWhiteSpace(incoming)
        ? incoming.ToString()
        : Guid.NewGuid().ToString("N")[..12];
    context.Items[RabbitMqTopology.CorrelationIdHeader] = correlationId;
    context.Response.Headers[RabbitMqTopology.CorrelationIdHeader] = correlationId;
    var logger = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("OrderApi.Http");
    using (logger.BeginScope("CorrelationId={CorrelationId}", correlationId))
    {
        await next();
    }
});
app.MapOpenApi();

var initLogger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Startup");
await DatabaseInitializer.EnsureDatabaseCreatedAsync(app.Services, initLogger);

app.MapGet("/", () => Results.Ok(new
{
    service = "OrderSystem.OrderApi",
    status = "running",
    endpoints = new[] { "POST /orders", "GET /orders", "GET /orders/{id}", "GET /orders/stats", "GET /health", "GET /openapi/v1.json" }
}));

app.MapGet("/health", async (OrderDbContext db, CancellationToken ct) =>
{
    try
    {
        var canConnect = await db.Database.CanConnectAsync(ct);
        if (!canConnect)
        {
            return Results.Json(new { status = "unhealthy", database = "disconnected" }, statusCode: 503);
        }

        var pendingOutbox = await db.OutboxMessages
            .CountAsync(m => m.SourceService == "OrderApi" && m.ProcessedAtUtc == null, ct);

        return Results.Ok(new
        {
            status = "healthy",
            service = "OrderApi",
            database = "connected",
            pendingOutboxMessages = pendingOutbox,
            timestampUtc = DateTime.UtcNow
        });
    }
    catch (Exception ex)
    {
        return Results.Json(new { status = "unhealthy", error = ex.Message }, statusCode: 503);
    }
});

var ordersGroup = app.MapGroup("/orders").WithTags("Orders");

ordersGroup.MapPost("/", async (
    CreateOrderRequest request,
    OrderDbContext db,
    HttpContext httpContext,
    ILoggerFactory loggerFactory,
    CancellationToken ct) =>
{
    var correlationId = httpContext.Items[RabbitMqTopology.CorrelationIdHeader]?.ToString()
        ?? Guid.NewGuid().ToString("N")[..12];
    var errors = OrderValidator.Validate(request);
    if (errors.Count > 0)
    {
        return Results.ValidationProblem(new Dictionary<string, string[]>
        {
            ["order"] = [.. errors]
        });
    }

    var now = DateTime.UtcNow;
    var orderId = Guid.NewGuid();
    var orderNumber = OrderValidator.GenerateOrderNumber(orderId, now);

    var items = request.Items.Select(item =>
    {
        var lineTotal = Math.Round(item.Quantity * item.UnitPrice, 2, MidpointRounding.AwayFromZero);
        return new OrderItem
        {
            Id = Guid.NewGuid(),
            OrderId = orderId,
            ProductName = item.ProductName.Trim(),
            Sku = string.IsNullOrWhiteSpace(item.Sku) ? null : item.Sku.Trim(),
            Quantity = item.Quantity,
            UnitPrice = Math.Round(item.UnitPrice, 2, MidpointRounding.AwayFromZero),
            LineTotal = lineTotal
        };
    }).ToList();

    var totalAmount = items.Sum(i => i.LineTotal);

    var order = new Order
    {
        Id = orderId,
        OrderNumber = orderNumber,
        CustomerName = request.CustomerName.Trim(),
        CustomerEmail = string.IsNullOrWhiteSpace(request.CustomerEmail) ? null : request.CustomerEmail.Trim(),
        Note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim(),
        Status = OrderStatus.Pending,
        TotalAmount = totalAmount,
        CreatedAtUtc = now,
        UpdatedAtUtc = now,
        Items = items,
        StatusHistories =
        [
            new OrderStatusHistory
            {
                Id = Guid.NewGuid(),
                OrderId = orderId,
                FromStatus = null,
                ToStatus = OrderStatus.Pending,
                Note = "Đơn hàng đã được tiếp nhận và đưa vào hàng đợi xử lý.",
                ChangedBy = "OrderApi",
                ChangedAtUtc = now
            }
        ]
    };

    var orderCreatedEvent = new OrderCreatedEvent(
        EventId: Guid.NewGuid(),
        OrderId: order.Id,
        OrderNumber: order.OrderNumber,
        CustomerName: order.CustomerName,
        CustomerEmail: order.CustomerEmail,
        TotalAmount: order.TotalAmount,
        ItemCount: order.Items.Count,
        CreatedAtUtc: order.CreatedAtUtc,
        CorrelationId: correlationId
    );

    var outboxMessage = new OutboxMessage
    {
        Id = orderCreatedEvent.EventId,
        SourceService = "OrderApi",
        EventType = nameof(OrderCreatedEvent),
        RoutingKey = RabbitMqTopology.OrderCreatedRoutingKey,
        Payload = JsonSerializer.Serialize(orderCreatedEvent, JsonDefaults.SerializerOptions),
        CreatedAtUtc = now
    };

    db.Orders.Add(order);
    db.OutboxMessages.Add(outboxMessage);
    await db.SaveChangesAsync(ct);

    var logger = loggerFactory.CreateLogger("OrderApi.CreateOrder");
    logger.LogInformation(
        "Created order {OrderNumber} ({OrderId}) for {CustomerName}, total={TotalAmount}, items={ItemCount}, correlationId={CorrelationId}. Queued outbox event {EventId}.",
        order.OrderNumber, order.Id, order.CustomerName, order.TotalAmount, order.Items.Count, correlationId, outboxMessage.Id);

    return Results.Created($"/orders/{order.Id}", order.ToDetailResponse());
})
.WithName("CreateOrder")
.Produces<OrderDetailResponse>(StatusCodes.Status201Created)
.ProducesValidationProblem();

ordersGroup.MapGet("/", async (
    OrderDbContext db,
    OrderStatus? status,
    string? search,
    int page = 1,
    int pageSize = 20,
    CancellationToken ct = default) =>
{
    page = Math.Max(1, page);
    pageSize = Math.Clamp(pageSize, 1, 100);

    var query = db.Orders
        .AsNoTracking()
        .Include(o => o.Items)
        .AsQueryable();

    if (status.HasValue)
    {
        query = query.Where(o => o.Status == status.Value);
    }

    if (!string.IsNullOrWhiteSpace(search))
    {
        var term = search.Trim();
        query = query.Where(o =>
            o.OrderNumber.Contains(term) ||
            o.CustomerName.Contains(term) ||
            (o.CustomerEmail != null && o.CustomerEmail.Contains(term)));
    }

    var totalCount = await query.CountAsync(ct);

    var orders = await query
        .OrderByDescending(o => o.CreatedAtUtc)
        .Skip((page - 1) * pageSize)
        .Take(pageSize)
        .ToListAsync(ct);

    var result = new PagedResult<OrderSummaryResponse>(
        orders.Select(o => o.ToSummaryResponse()).ToList(),
        totalCount,
        page,
        pageSize);

    return Results.Ok(result);
})
.WithName("GetOrders")
.Produces<PagedResult<OrderSummaryResponse>>();

ordersGroup.MapGet("/stats", async (OrderDbContext db, CancellationToken ct) =>
{
    var grouped = await db.Orders
        .AsNoTracking()
        .GroupBy(o => o.Status)
        .Select(g => new
        {
            Status = g.Key,
            Count = g.Count(),
            Revenue = g.Sum(x => x.TotalAmount)
        })
        .ToListAsync(ct);

    int CountOf(OrderStatus s) => grouped.FirstOrDefault(g => g.Status == s)?.Count ?? 0;
    decimal completedRevenue = grouped.FirstOrDefault(g => g.Status == OrderStatus.Completed)?.Revenue ?? 0m;

    return Results.Ok(new OrderStatsResponse(
        TotalOrders: grouped.Sum(g => g.Count),
        PendingCount: CountOf(OrderStatus.Pending),
        ProcessingCount: CountOf(OrderStatus.Processing),
        CompletedCount: CountOf(OrderStatus.Completed),
        FailedCount: CountOf(OrderStatus.Failed),
        TotalCompletedRevenue: completedRevenue));
})
.WithName("GetOrderStats")
.Produces<OrderStatsResponse>();

ordersGroup.MapGet("/{id:guid}", async (Guid id, OrderDbContext db, CancellationToken ct) =>
{
    var order = await db.Orders
        .AsNoTracking()
        .Include(o => o.Items)
        .Include(o => o.StatusHistories)
        .FirstOrDefaultAsync(o => o.Id == id, ct);

    return order is null
        ? Results.NotFound(new { message = $"Không tìm thấy đơn hàng với ID '{id}'." })
        : Results.Ok(order.ToDetailResponse());
})
.WithName("GetOrderById")
.Produces<OrderDetailResponse>()
.Produces(StatusCodes.Status404NotFound);

app.Run();
