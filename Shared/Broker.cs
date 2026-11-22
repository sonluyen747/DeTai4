using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using System.Text.Json;

namespace DeTai4;

public static class Broker
{
    public const string Kitchen = "kitchen.orders", Events = "notifications.events", Exchange = "orders.events";
    public static string Dead(string q) => q == Kitchen ? "kitchen.dead" : "notifications.dead";

    public static async Task Run(string uri, Func<IChannel,CancellationToken,Task> job,
        Action<Exception> log, CancellationToken stop)
    {
        var factory = new ConnectionFactory { Uri = new Uri(uri), AutomaticRecoveryEnabled = false };
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await using var conn = await factory.CreateConnectionAsync(stop);
                await using var ch = await conn.CreateChannelAsync(new CreateChannelOptions(true,true),stop);
                using var session = CancellationTokenSource.CreateLinkedTokenSource(stop);
                ch.ChannelShutdownAsync += (_,_) => { session.Cancel(); return Task.CompletedTask; };
                await ch.ExchangeDeclareAsync(Exchange, ExchangeType.Fanout, durable:true, autoDelete:false);
                foreach (var q in new[] { Kitchen, Events })
                {
                    await ch.QueueDeclareAsync(Dead(q),true,false,false,new Dictionary<string,object?> {
                        ["x-queue-type"]="quorum"
                    });
                    await ch.QueueDeclareAsync(q,true,false,false,new Dictionary<string,object?> {
                        ["x-queue-type"]="quorum", ["x-delivery-limit"]=5,
                        ["x-dead-letter-exchange"]="", ["x-dead-letter-routing-key"]=Dead(q),
                        ["x-dead-letter-strategy"]="at-least-once", ["x-overflow"]="reject-publish"
                    });
                }
                await ch.QueueBindAsync(Events,Exchange,"");
                if (ch.IsOpen) await job(ch,session.Token);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { break; }
            catch (Exception e) { log(e); }
            await Task.Delay(1500,stop);
        }
    }

    // Confirm tracking makes BasicPublishAsync fail on nack or mandatory return.
    public static async Task Publish(IChannel ch,string exchange,string key,Guid id,
        ReadOnlyMemory<byte> body,CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        var props = new BasicProperties { Persistent=true, MessageId=id.ToString(), ContentType="application/json" };
        await ch.BasicPublishAsync(exchange,key,true,props,body,timeout.Token);
    }

    public static async Task Consume(IChannel ch,string queue,int attempts,int retryMs,
        Func<OrderEvent,CancellationToken,Task> handle,Action<bool> ready,Action<Exception> log,CancellationToken ct)
    {
        await ch.BasicQosAsync(0,1,false,ct);
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var consumer = new AsyncEventingBasicConsumer(ch);
        consumer.UnregisteredAsync += (_,_) => { done.TrySetResult(); return Task.CompletedTask; };
        consumer.ReceivedAsync += async (_,delivery) => {
            try
            {
                var body = delivery.Body.ToArray();
                for (int i=1; ; i++)
                {
                    try
                    {
                        var ev = JsonSerializer.Deserialize<OrderEvent>(body,JsonSerializerOptions.Web);
                        if (ev is null || !ev.Valid() || (queue==Kitchen && ev.Status!="Pending"))
                            throw new InvalidDataException("Invalid order event");
                        await handle(ev,ct);
                        break;
                    }
                    catch (Exception e) when (!ct.IsCancellationRequested)
                    {
                        log(e);
                        if (i>=attempts)
                        {
                            await Publish(ch,"",Dead(queue),Guid.NewGuid(),body,ct);
                            break;
                        }
                        await Task.Delay(retryMs,ct);
                    }
                }
                await ch.BasicAckAsync(delivery.DeliveryTag,false,ct);
            }
            catch (Exception e) { done.TrySetException(e); }
        };
        await ch.BasicConsumeAsync(queue,false,consumer,ct);
        ready(true);
        try { await done.Task.WaitAsync(ct); }
        finally { ready(false); }
    }
}
