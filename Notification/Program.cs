using System.Text.Json;
using System.Threading.Channels;
using DeTai4;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSingleton<Hub>();
builder.Services.AddHostedService<Subscriber>();
builder.Services.AddHttpClient("orders",client => {
    client.BaseAddress = new Uri(builder.Configuration["API_URL"]!);
    client.Timeout = TimeSpan.FromSeconds(5);
}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { UseCookies=false, AllowAutoRedirect=false });
var app = builder.Build();
app.MapGet("/health",(Hub hub) => Results.Json(new { ok=hub.Ready },statusCode:hub.Ready?200:503));
app.MapGet("/events/orders/{id}",async (string id,HttpContext ctx,Hub hub,IHttpClientFactory clients,CancellationToken ct) => {
    var response = ctx.Response;
    async Task Fail(int status,string code,string message)
    {
        response.StatusCode=status;
        await response.WriteAsJsonAsync(new { error=new { code,message } },ct);
    }
    if (!Guid.TryParseExact(id,"D",out var key)) { await Fail(400,"INVALID_ID","Mã đơn không hợp lệ."); return; }
    using var api = clients.CreateClient("orders");
    if (ctx.Request.Cookies["bep_session"] is { Length:64 } token && token.All(char.IsAsciiHexDigit))
        api.DefaultRequestHeaders.Add("Cookie","bep_session="+token);
    try
    {
        using var check = await api.GetAsync("/orders/"+key,ct);
        if (!check.IsSuccessStatusCode) {
            response.StatusCode=(int)check.StatusCode;
            response.ContentType="application/json";
            await check.Content.CopyToAsync(response.Body,ct);
            return;
        }
    }
    catch (Exception) when (!ct.IsCancellationRequested) {
        await Fail(503,"UNAVAILABLE","Không thể kiểm tra đơn."); return;
    }
    var channel = hub.Join(key);
    if (channel is null) { await Fail(503,"UNAVAILABLE","Đang kết nối lại với bếp."); return; }
    try
    {
        response.ContentType="text/event-stream";
        response.Headers.CacheControl="no-cache, no-transform";
        response.Headers["X-Accel-Buffering"]="no";
        await response.WriteAsync("retry: 2000\n: connected\n\n",ct);
        await response.Body.FlushAsync(ct);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
        var tick = timer.WaitForNextTickAsync(ct).AsTask();
        var data = channel.Reader.WaitToReadAsync(ct).AsTask();
        while (!ct.IsCancellationRequested)
        {
            if (await Task.WhenAny(tick,data)==tick)
            {
                if (!await tick) break;
                using var verify = await api.GetAsync("/orders/"+key,ct);
                if (!verify.IsSuccessStatusCode) break;
                await response.WriteAsync(": heartbeat\n\n",ct);
                tick=timer.WaitForNextTickAsync(ct).AsTask();
            }
            else
            {
                if (!await data) break;
                using var access = await api.GetAsync("/orders/"+key,ct);
                if (!access.IsSuccessStatusCode) break;
                while (channel.Reader.TryRead(out var ev))
                    await response.WriteAsync($"id: {ev.EventId}\nevent: order-status\ndata: {JsonSerializer.Serialize(ev,JsonSerializerOptions.Web)}\n\n",ct);
                data=channel.Reader.WaitToReadAsync(ct).AsTask();
            }
            await response.Body.FlushAsync(ct);
        }
    }
    finally { hub.Leave(channel); }
});
app.Run();

sealed class Hub
{
    readonly Dictionary<Channel<OrderEvent>,Guid> clients = new();
    public volatile bool Ready;
    public Channel<OrderEvent>? Join(Guid id)
    {
        lock (clients) {
            if (!Ready) return null;
            var channel=Channel.CreateBounded<OrderEvent>(16);
            clients.Add(channel,id);
            return channel;
        }
    }
    public void Leave(Channel<OrderEvent> channel)
    {
        lock (clients) { clients.Remove(channel); channel.Writer.TryComplete(); }
    }
    public void Connection(bool ready)
    {
        lock (clients) {
            Ready=ready;
            if (!ready) foreach(var client in clients.Keys) client.Writer.TryComplete();
        }
    }
    public void Send(OrderEvent ev)
    {
        lock (clients) foreach(var (client,id) in clients)
            if (ev.OrderId==id && !client.Writer.TryWrite(ev)) client.Writer.TryComplete();
    }
}

sealed class Subscriber(Hub hub,IConfiguration config,ILogger<Subscriber> log) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stop) =>
        Broker.Run(config["AMQP_URL"]!, (ch,ct) =>
            Broker.Consume(ch,Broker.Events,1,0,(ev,_) => {
                hub.Send(ev);
                log.LogInformation("SSE {OrderId} v{Version}",ev.OrderId,ev.Version);
                return Task.CompletedTask;
            },hub.Connection,ex => log.LogWarning(ex,"Invalid event"),ct),
            ex => log.LogWarning(ex,"Reconnecting notifications"),stop);
}
