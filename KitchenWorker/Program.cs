using DeTai4;
var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddHostedService<Kitchen>();
await builder.Build().RunAsync();

sealed class Kitchen(IConfiguration config, ILogger<Kitchen> log) : BackgroundService
{
    readonly Store db = new(() => new Npgsql.NpgsqlConnection(config.GetConnectionString("Orders")));
    protected override Task ExecuteAsync(CancellationToken stop) =>
        Broker.Run(config["AMQP_URL"]!, (ch,ct) =>
            Broker.Consume(ch,Broker.Kitchen,config.GetValue("MAX_ATTEMPTS",3),
                config.GetValue("RETRY_DELAY_MS",1000),Prepare,
                live => log.LogInformation("Kitchen connected {Live}", live),
                ex => log.LogError(ex,"Kitchen processing failed"),ct),
            ex => log.LogWarning(ex,"Reconnecting kitchen"),stop);

    async Task Prepare(OrderEvent ev,CancellationToken ct)
    {
        var id = ev.OrderId;
        var state = await db.State(id);
        if (state.Status=="Pending")
        {
            await Task.Delay(config.GetValue("START_DELAY_MS",2500),ct);
            if (await db.Change(id,"Preparing")) log.LogInformation("Preparing {OrderId}",id);
            state = await db.State(id);
        }
        if (state.Status is "Cancelled" or "Ready") return;
        if (state.Status!="Preparing") throw new InvalidOperationException(state.Status);
        var remaining = Math.Max(0,config.GetValue("COOK_TIME_MS",8000)-state.Elapsed);
        await Task.Delay(TimeSpan.FromMilliseconds(remaining),ct);
        if (await db.Change(id,"Ready")) log.LogInformation("Ready {OrderId}",id);
    }
}
