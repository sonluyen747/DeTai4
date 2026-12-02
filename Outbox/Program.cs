using DeTai4;
using System.Text.Json;
var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddHostedService<Relay>();
await builder.Build().RunAsync();

sealed class Relay(IConfiguration config,ILogger<Relay> log) : BackgroundService
{
    readonly Store db = new(() => new Npgsql.NpgsqlConnection(config.GetConnectionString("Orders")));
    protected override Task ExecuteAsync(CancellationToken stop) =>
        Broker.Run(config["AMQP_URL"]!, async (ch,ct) => {
            while (!ct.IsCancellationRequested)
            {
                var sent = await db.Relay(async ev => {
                    var body = JsonSerializer.SerializeToUtf8Bytes(ev,JsonSerializerOptions.Web);
                    if (ev.Status=="Pending")
                        await Broker.Publish(ch,"",Broker.Kitchen,ev.EventId,body,ct);
                    await Broker.Publish(ch,Broker.Exchange,"",ev.EventId,body,ct);
                    log.LogInformation("Published {OrderId} {Status} v{Version}",ev.OrderId,ev.Status,ev.Version);
                },ct);
                if (!sent) await Task.Delay(config.GetValue("OUTBOX_POLL_MS",250),ct);
            }
        },ex => log.LogWarning(ex,"Retrying unpublished events"),stop);
}
