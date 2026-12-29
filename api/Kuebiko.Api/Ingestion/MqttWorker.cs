using System.Buffers;
using Kuebiko.Api.Contract;
using Kuebiko.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MQTTnet;
using MQTTnet.Formatter;
using MQTTnet.Protocol;
using Npgsql;

namespace Kuebiko.Api.Ingestion;

public sealed class MqttOptions
{
    public string Host { get; set; } = "localhost";
    public int Port { get; set; } = 1883;

    /// <summary>Fixed, so that the broker keeps the events of this client while the API restarts.</summary>
    public string ClientId { get; set; } = "kuebiko-api";
}

public sealed class MqttWorker(
    IDbContextFactory<OperationsContext> databases, RobotRegistry registry, Ingestor ingestor,
    IOptions<MqttOptions> options, TimeProvider clock, ILogger<MqttWorker> logger) : BackgroundService
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(1);
    private volatile bool _subscribed;

    public bool Subscribed => _subscribed;

    protected override async Task ExecuteAsync(CancellationToken stopping)
    {
        await RetryAsync(async () =>
        {
            await using var database = await databases.CreateDbContextAsync(stopping);
            await database.Database.MigrateAsync(stopping);
            await registry.RestoreAsync(database, stopping);
        }, stopping);

        using var client = new MqttClientFactory().CreateMqttClient();
        client.ApplicationMessageReceivedAsync += received => OnMessageAsync(received, stopping);
        client.DisconnectedAsync += _ =>
        {
            _subscribed = false;
            return Task.CompletedTask;
        };
        try
        {
            while (true)
            {
                if (!client.IsConnected)
                    await ConnectAsync(client, stopping);
                await Task.Delay(RetryDelay, stopping);
            }
        }
        finally
        {
            if (client.IsConnected)
                await client.DisconnectAsync(new MqttClientDisconnectOptions
                {
                    // Otherwise a clean disconnect would end the session, and the events with it.
                    SessionExpiryInterval = SessionExpirySeconds,
                }, CancellationToken.None);
        }
    }

    private const uint SessionExpirySeconds = 3600;

    private async Task ConnectAsync(IMqttClient client, CancellationToken stopping)
    {
        try
        {
            await client.ConnectAsync(new MqttClientOptionsBuilder()
                .WithTcpServer(options.Value.Host, options.Value.Port)
                .WithProtocolVersion(MqttProtocolVersion.V500)
                .WithClientId(options.Value.ClientId)
                .WithCleanStart(false)
                .WithSessionExpiryInterval(SessionExpirySeconds)
                .WithKeepAlivePeriod(TimeSpan.FromSeconds(5))
                .Build(), stopping);
            var subscription = new MqttClientSubscribeOptionsBuilder();
            foreach (var filter in MessageParser.TopicFilters)
                subscription.WithTopicFilter(filter, MqttQualityOfServiceLevel.AtLeastOnce);
            await client.SubscribeAsync(subscription.Build(), stopping);
            _subscribed = client.IsConnected;
            logger.LogInformation("Listening to the broker at {Host}:{Port}", options.Value.Host, options.Value.Port);
        }
        catch (Exception exception) when (!stopping.IsCancellationRequested)
        {
            logger.LogWarning("Broker unavailable: {Error}", exception.Message);
            if (client.IsConnected) // Connected but not subscribed: start over.
                await client.DisconnectAsync(new MqttClientDisconnectOptions(), CancellationToken.None);
        }
    }

    /// <summary>MQTTnet waits for one message before delivering the next, so they are processed in order.</summary>
    private async Task OnMessageAsync(MqttApplicationMessageReceivedEventArgs received, CancellationToken stopping)
    {
        var receivedAt = clock.GetUtcNow();
        received.AutoAcknowledge = false;
        var topic = received.ApplicationMessage.Topic;
        try
        {
            var message = MessageParser.Parse(topic, received.ApplicationMessage.Payload.ToArray());
            var isNew = false;
            await RetryAsync(async () => isNew = await ingestor.IngestAsync(message, receivedAt, stopping), stopping);
            Count(topic, isNew ? "saved" : "repeated");
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
            return; // Not acknowledged: the broker delivers it again after the restart.
        }
        catch (ContractException exception)
        {
            Count(topic, "refused");
            logger.LogWarning("Message refused: {Error}", exception.Message);
        }
        catch (Exception exception)
        {
            // Retrying a message that can never be saved would block all the others.
            Count(topic, "discarded");
            logger.LogError(exception, "Message on {Topic} discarded", topic);
        }
        try
        {
            await received.AcknowledgeAsync(stopping);
        }
        catch (Exception exception)
        {
            // Already saved: when the broker delivers it again, it is ignored as repeated.
            logger.LogDebug(exception, "Message on {Topic} not acknowledged", topic);
        }
    }

    private static void Count(string topic, string result) => Observability.Messages.Add(1,
        new("channel", topic[(topic.LastIndexOf('/') + 1)..]), new("result", result));

    private async Task RetryAsync(Func<Task> action, CancellationToken stopping)
    {
        while (true)
        {
            try
            {
                await action();
                return;
            }
            catch (Exception exception) when (IsTransient(exception) && !stopping.IsCancellationRequested)
            {
                logger.LogWarning("Database unavailable, trying again: {Error}", exception.GetBaseException().Message);
                await Task.Delay(RetryDelay, stopping);
            }
        }
    }

    private static bool IsTransient(Exception? exception) =>
        exception is not null && (exception is NpgsqlException { IsTransient: true } || IsTransient(exception.InnerException));
}
