using System.Text.Json;
using System.Text.Json.Serialization;
using OrderSystem.Contracts.Messaging;
using OrderSystem.NotificationService.Hubs;
using OrderSystem.NotificationService.Services;
using OrderSystem.NotificationService.Workers;

var builder = WebApplication.CreateBuilder(args);

builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
});

builder.Services.AddSignalR()
    .AddJsonProtocol(options =>
    {
        options.PayloadSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
        options.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter());
    });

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
            policy.SetIsOriginAllowed(_ => true)
                  .AllowAnyHeader()
                  .AllowAnyMethod()
                  .AllowCredentials();
        }
    });
});

builder.Services.Configure<RabbitMqOptions>(builder.Configuration.GetSection(RabbitMqOptions.SectionName));
builder.Services.AddSingleton<RabbitMqConnectionProvider>();
builder.Services.AddSingleton<RecentNotificationStore>();
builder.Services.AddHostedService<OrderStatusConsumerWorker>();

var app = builder.Build();

app.UseCors();
app.Use(async (context, next) =>
{
    var correlationId = context.Request.Headers.TryGetValue(RabbitMqTopology.CorrelationIdHeader, out var incoming)
        && !string.IsNullOrWhiteSpace(incoming)
        ? incoming.ToString()
        : Guid.NewGuid().ToString("N")[..12];
    context.Response.Headers[RabbitMqTopology.CorrelationIdHeader] = correlationId;
    await next();
});

app.MapGet("/", () => Results.Ok(new
{
    service = "OrderSystem.NotificationService",
    status = "running",
    signalRHub = OrderNotificationHub.HubPath,
    endpoints = new[] { OrderNotificationHub.HubPath, "GET /notifications/recent", "GET /health" }
}));

app.MapGet("/health", (RabbitMqConnectionProvider rabbitMq) =>
{
    var mqStatus = rabbitMq.IsConnected ? "connected" : "reconnecting";
    return Results.Ok(new
    {
        status = rabbitMq.IsConnected ? "healthy" : "degraded",
        service = "NotificationService",
        rabbitMq = mqStatus,
        signalRHub = OrderNotificationHub.HubPath,
        timestampUtc = DateTime.UtcNow
    });
});

app.MapGet("/notifications/recent", (RecentNotificationStore store) =>
    Results.Ok(store.GetRecent()));

app.MapHub<OrderNotificationHub>(OrderNotificationHub.HubPath);

app.Run();
