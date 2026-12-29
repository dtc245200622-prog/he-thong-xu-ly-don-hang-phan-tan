using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OrderSystem.Contracts.Messaging;
using OrderSystem.Infrastructure.Data;

namespace OrderSystem.Infrastructure.Outbox;

public sealed class OutboxOptions
{
    public const string SectionName = "Outbox";

    public string SourceService { get; set; } = "OrderApi";
    public int PollIntervalMs { get; set; } = 350;
    public int BatchSize { get; set; } = 20;
    public int MaxRetries { get; set; } = 10;
}

public sealed class OutboxPublisherWorker(
    IServiceScopeFactory scopeFactory,
    RabbitMqConnectionProvider rabbitMq,
    IOptions<OutboxOptions> options,
    ILogger<OutboxPublisherWorker> logger) : BackgroundService
{
    private readonly OutboxOptions _options = options.Value;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation(
            "OutboxPublisherWorker started for source service '{SourceService}' (poll={PollMs}ms).",
            _options.SourceService, _options.PollIntervalMs);

        while (!stoppingToken.IsCancellationRequested)
        {
            var publishedAny = false;
            try
            {
                publishedAny = await DispatchBatchAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Unexpected error while dispatching outbox messages for {SourceService}.", _options.SourceService);
            }

            if (!publishedAny)
            {
                try
                {
                    await Task.Delay(_options.PollIntervalMs, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
            }
        }
    }

    public async Task<bool> DispatchBatchAsync(CancellationToken cancellationToken)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OrderDbContext>();
        var now = DateTime.UtcNow;

        var messages = await db.OutboxMessages
            .Where(m => m.SourceService == _options.SourceService
                        && m.ProcessedAtUtc == null
                        && m.RetryCount < _options.MaxRetries
                        && (m.NextAttemptAtUtc == null || m.NextAttemptAtUtc <= now))
            .OrderBy(m => m.CreatedAtUtc)
            .Take(_options.BatchSize)
            .ToListAsync(cancellationToken);

        if (messages.Count == 0)
        {
            return false;
        }

        foreach (var message in messages)
        {
            try
            {
                await rabbitMq.PublishJsonAsync(
                    routingKey: message.RoutingKey,
                    jsonPayload: message.Payload,
                    messageType: message.EventType,
                    messageId: message.Id,
                    cancellationToken: cancellationToken);

                message.ProcessedAtUtc = DateTime.UtcNow;
                message.LastError = null;
                message.NextAttemptAtUtc = null;

                logger.LogInformation(
                    "Published outbox message {MessageId} ({EventType}) via routing key '{RoutingKey}'.",
                    message.Id, message.EventType, message.RoutingKey);
            }
            catch (Exception ex)
            {
                message.RetryCount++;
                message.LastError = ex.Message.Length > 1000 ? ex.Message[..1000] : ex.Message;
                var backoffSeconds = Math.Min(60, Math.Pow(2, Math.Min(message.RetryCount, 6)));
                message.NextAttemptAtUtc = DateTime.UtcNow.AddSeconds(backoffSeconds);

                logger.LogWarning(
                    ex,
                    "Failed to publish outbox message {MessageId} (attempt {Attempt}/{MaxRetries}). Next retry in {Backoff}s.",
                    message.Id, message.RetryCount, _options.MaxRetries, backoffSeconds);
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        return true;
    }
}
