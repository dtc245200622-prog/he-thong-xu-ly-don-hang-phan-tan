using Microsoft.EntityFrameworkCore;
using OrderSystem.Contracts.Messaging;
using OrderSystem.Infrastructure.Data;
using OrderSystem.Infrastructure.Outbox;
using OrderSystem.OrderWorker;

var builder = Host.CreateApplicationBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("OrderDb")
    ?? throw new InvalidOperationException("Connection string 'OrderDb' is missing.");

builder.Services.AddDbContext<OrderDbContext>(options =>
    options.UseSqlServer(connectionString, sql =>
        sql.EnableRetryOnFailure(maxRetryCount: 5, maxRetryDelay: TimeSpan.FromSeconds(10), errorNumbersToAdd: null)));

builder.Services.Configure<RabbitMqOptions>(builder.Configuration.GetSection(RabbitMqOptions.SectionName));
builder.Services.Configure<OrderProcessingOptions>(builder.Configuration.GetSection(OrderProcessingOptions.SectionName));
builder.Services.Configure<OutboxOptions>(options =>
{
    builder.Configuration.GetSection(OutboxOptions.SectionName).Bind(options);
    options.SourceService = "OrderWorker";
});

builder.Services.AddSingleton<RabbitMqConnectionProvider>();
builder.Services.AddScoped<OrderProcessor>();
builder.Services.AddHostedService<OutboxPublisherWorker>();
builder.Services.AddHostedService<OrderConsumerWorker>();

var host = builder.Build();

var initLogger = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Startup");
await DatabaseInitializer.EnsureDatabaseCreatedAsync(host.Services, initLogger);

await host.RunAsync();
