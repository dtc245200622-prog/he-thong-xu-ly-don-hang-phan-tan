using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR;
using OrderSystem.Contracts;
using OrderSystem.Contracts.Events;
using OrderSystem.Contracts.Messaging;
using OrderSystem.NotificationService.Hubs;
using OrderSystem.NotificationService.Services;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace OrderSystem.NotificationService.Workers;

public sealed class OrderStatusConsumerWorker(
    RabbitMqConnectionProvider rabbitMq,
    IHubContext<OrderNotificationHub> hubContext,
    RecentNotificationStore recentStore,
    ILogger<OrderStatusConsumerWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("OrderStatusConsumerWorker starting...");

        while (!stoppingToken.IsCancellationRequested)
        {
            IChannel? channel = null;
            try
            {
                var connection = await rabbitMq.GetConnectionAsync(stoppingToken);
                channel = await connection.CreateChannelAsync(cancellationToken: stoppingToken);
                await RabbitMqConnectionProvider.EnsureTopologyAsync(channel, stoppingToken);

                await channel.BasicQosAsync(prefetchSize: 0, prefetchCount: 10, global: false, cancellationToken: stoppingToken);

                var consumer = new AsyncEventingBasicConsumer(channel);
                var currentChannel = channel;

                consumer.ReceivedAsync += async (_, ea) =>
                {
                    await HandleMessageAsync(currentChannel, ea, stoppingToken);
                };

                var consumerTag = await channel.BasicConsumeAsync(
                    queue: RabbitMqTopology.OrderStatusChangedNotificationQueue,
                    autoAck: false,
                    consumer: consumer,
                    cancellationToken: stoppingToken);

                logger.LogInformation(
                    "Notification consumer listening on queue '{Queue}' (consumerTag={ConsumerTag}).",
                    RabbitMqTopology.OrderStatusChangedNotificationQueue, consumerTag);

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
                logger.LogError(ex, "OrderStatusConsumerWorker loop error. Retrying in 5s...");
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
        OrderStatusChangedEvent? statusEvent;

        try
        {
            statusEvent = JsonSerializer.Deserialize<OrderStatusChangedEvent>(rawJson, JsonDefaults.SerializerOptions);
        }
        catch (JsonException ex)
        {
            logger.LogError(ex, "Malformed OrderStatusChangedEvent JSON. Sending to DLQ. Payload: {Payload}", rawJson);
            await channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: false, cancellationToken: stoppingToken);
            return;
        }

        if (statusEvent is null || statusEvent.OrderId == Guid.Empty)
        {
            logger.LogError("Empty or invalid OrderStatusChangedEvent. Sending to DLQ.");
            await channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: false, cancellationToken: stoppingToken);
            return;
        }

        try
        {
            recentStore.Add(statusEvent);

            await hubContext.Clients.All.SendAsync(
                OrderNotificationHub.OrderStatusChangedMethod,
                statusEvent,
                stoppingToken);

            var groupName = OrderNotificationHub.GetGroupName(statusEvent.OrderId.ToString());
            await hubContext.Clients.Group(groupName).SendAsync(
                OrderNotificationHub.OrderStatusChangedForOrderMethod,
                statusEvent,
                stoppingToken);

            logger.LogInformation(
                "Broadcasted SignalR notification for order {OrderNumber}: {FromStatus} -> {ToStatus} (correlationId={CorrelationId}).",
                statusEvent.OrderNumber, statusEvent.PreviousStatus, statusEvent.NewStatus, statusEvent.CorrelationId ?? "-");

            await channel.BasicAckAsync(ea.DeliveryTag, multiple: false, cancellationToken: stoppingToken);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to push SignalR notification for order {OrderNumber}. Waiting 1s before requeue.", statusEvent.OrderNumber);
            await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
            await channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: true, cancellationToken: stoppingToken);
        }
    }
}
