using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using OrderSystem.Contracts;
using OrderSystem.Contracts.Events;
using OrderSystem.Contracts.Messaging;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace OrderSystem.OrderWorker;

public sealed class OrderConsumerWorker(
    IServiceScopeFactory scopeFactory,
    RabbitMqConnectionProvider rabbitMq,
    IOptions<RabbitMqOptions> rabbitOptions,
    IOptions<OrderProcessingOptions> processingOptions,
    ILogger<OrderConsumerWorker> logger) : BackgroundService
{
    private readonly RabbitMqOptions _rabbitOptions = rabbitOptions.Value;
    private readonly OrderProcessingOptions _processingOptions = processingOptions.Value;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("OrderConsumerWorker starting...");

        while (!stoppingToken.IsCancellationRequested)
        {
            IChannel? channel = null;
            try
            {
                var connection = await rabbitMq.GetConnectionAsync(stoppingToken);
                channel = await connection.CreateChannelAsync(cancellationToken: stoppingToken);
                await RabbitMqConnectionProvider.EnsureTopologyAsync(channel, stoppingToken);

                await channel.BasicQosAsync(
                    prefetchSize: 0,
                    prefetchCount: _processingOptions.PrefetchCount,
                    global: false,
                    cancellationToken: stoppingToken);

                var consumer = new AsyncEventingBasicConsumer(channel);
                var currentChannel = channel;

                consumer.ReceivedAsync += async (_, ea) =>
                {
                    await HandleMessageAsync(currentChannel, ea, stoppingToken);
                };

                var consumerTag = await channel.BasicConsumeAsync(
                    queue: RabbitMqTopology.OrderCreatedQueue,
                    autoAck: false,
                    consumer: consumer,
                    cancellationToken: stoppingToken);

                logger.LogInformation(
                    "Listening on queue '{Queue}' (consumerTag={ConsumerTag}, prefetch={Prefetch}).",
                    RabbitMqTopology.OrderCreatedQueue, consumerTag, _processingOptions.PrefetchCount);

                // Wait until cancellation or channel closure
                var closedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                channel.ChannelShutdownAsync += (_, _) =>
                {
                    closedTcs.TrySetResult();
                    return Task.CompletedTask;
                };

                using var reg = stoppingToken.Register(() => closedTcs.TrySetResult());
                await closedTcs.Task;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "OrderConsumerWorker connection/consume loop failed. Retrying in 5s...");
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
            finally
            {
                if (channel is not null)
                {
                    await channel.DisposeAsync();
                }
            }
        }
    }

    private async Task HandleMessageAsync(
        IChannel channel,
        BasicDeliverEventArgs ea,
        CancellationToken stoppingToken)
    {
        var rawJson = Encoding.UTF8.GetString(ea.Body.Span);
        OrderCreatedEvent? orderEvent;

        try
        {
            orderEvent = JsonSerializer.Deserialize<OrderCreatedEvent>(rawJson, JsonDefaults.SerializerOptions);
        }
        catch (JsonException ex)
        {
            logger.LogError(ex, "Malformed OrderCreatedEvent JSON. Sending to DLQ. Payload: {Payload}", rawJson);
            await channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: false, cancellationToken: stoppingToken);
            return;
        }

        if (orderEvent is null || orderEvent.OrderId == Guid.Empty)
        {
            logger.LogError("Empty or invalid OrderCreatedEvent. Sending to DLQ. Payload: {Payload}", rawJson);
            await channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: false, cancellationToken: stoppingToken);
            return;
        }

        try
        {
            using var scope = scopeFactory.CreateScope();
            var processor = scope.ServiceProvider.GetRequiredService<OrderProcessor>();
            await processor.ProcessAsync(orderEvent, stoppingToken);

            await channel.BasicAckAsync(ea.DeliveryTag, multiple: false, cancellationToken: stoppingToken);
        }
        catch (Exception ex)
        {
            var retryCount = GetRetryCount(ea.BasicProperties?.Headers);
            if (retryCount < _rabbitOptions.MaxRetries)
            {
                var nextRetry = retryCount + 1;
                logger.LogWarning(
                    ex,
                    "Error processing order {OrderNumber} ({OrderId}). Scheduling retry {Retry}/{MaxRetries}.",
                    orderEvent.OrderNumber, orderEvent.OrderId, nextRetry, _rabbitOptions.MaxRetries);

                await Task.Delay(TimeSpan.FromSeconds(Math.Min(5, nextRetry * 2)), stoppingToken);

                var headers = new Dictionary<string, object?>(ea.BasicProperties?.Headers ?? new Dictionary<string, object?>())
                {
                    [RabbitMqTopology.RetryCountHeader] = nextRetry
                };

                var republishProps = new BasicProperties
                {
                    ContentType = "application/json",
                    ContentEncoding = "utf-8",
                    DeliveryMode = DeliveryModes.Persistent,
                    MessageId = ea.BasicProperties?.MessageId ?? Guid.NewGuid().ToString(),
                    Type = ea.BasicProperties?.Type ?? nameof(OrderCreatedEvent),
                    Headers = headers,
                    Timestamp = new AmqpTimestamp(DateTimeOffset.UtcNow.ToUnixTimeSeconds())
                };

                await channel.BasicPublishAsync(
                    exchange: RabbitMqTopology.OrdersExchange,
                    routingKey: RabbitMqTopology.OrderCreatedRoutingKey,
                    mandatory: false,
                    basicProperties: republishProps,
                    body: ea.Body,
                    cancellationToken: stoppingToken);

                await channel.BasicAckAsync(ea.DeliveryTag, multiple: false, cancellationToken: stoppingToken);
            }
            else
            {
                logger.LogError(
                    ex,
                    "Exceeded max retries ({MaxRetries}) for order {OrderNumber} ({OrderId}). Routing message to DLQ.",
                    _rabbitOptions.MaxRetries, orderEvent.OrderNumber, orderEvent.OrderId);

                await channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: false, cancellationToken: stoppingToken);
            }
        }
    }

    private static int GetRetryCount(IDictionary<string, object?>? headers)
    {
        if (headers is null || !headers.TryGetValue(RabbitMqTopology.RetryCountHeader, out var value) || value is null)
        {
            return 0;
        }

        return value switch
        {
            int i => i,
            long l => (int)l,
            byte b => b,
            byte[] bytes when int.TryParse(Encoding.UTF8.GetString(bytes), out var parsed) => parsed,
            _ => 0
        };
    }
}
