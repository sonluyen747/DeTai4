using DeTai4;
using System.Text.Json;
using System.Net.Http.Json;
using System.Net;

int count = 0;
void Assert(bool ok,string name) {
    if (!ok) throw new Exception(name);
    Console.WriteLine("PASS " + name);
    count++;
}
Assert(new OrderInput("Sơn",[new(1,2),new(2,1)]).Valid(),"multiple items");
Assert(!new OrderInput(" ",[new(1,1)]).Valid(),"blank name");
Assert(!new OrderInput("Sơn",[]).Valid(),"empty cart");
Assert(!new OrderInput("Sơn",[null]).Valid(),"null item");
Assert(!new OrderInput("Sơn",[new(1,1),new(1,2)]).Valid(),"duplicate item");
Assert(!new OrderInput("Sơn",[new(-1,1)]).Valid(),"bad id");
Assert(!new OrderInput("Sơn",[new(1,0)]).Valid(),"zero quantity");
Assert(!new OrderInput("Sơn",[new(1,100)]).Valid(),"quantity limit");
var ev = new OrderEvent(Guid.NewGuid(),Guid.NewGuid(),"Pending",1,DateTime.UtcNow);
var json = JsonSerializer.Serialize(ev,JsonSerializerOptions.Web);
Assert(json.Contains("\"orderId\"") && JsonSerializer.Deserialize<OrderEvent>(json,JsonSerializerOptions.Web)==ev,"event wire format");
Assert(ev.Valid() && !(ev with { Status="Ready" }).Valid(),"unexpected event version");
Assert((ev with { Status="Cancelled", Version=2 }).Valid(),"cancelled event");
Assert((ev with { Status="Ready", Version=3 }).Valid(),"ready event");
if (args.Length == 1)
{
    using var client = new HttpClient { BaseAddress = new Uri(args[0]), Timeout = TimeSpan.FromSeconds(60) };
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
    var ct = deadline.Token;
    var menu = await client.GetFromJsonAsync<JsonElement>("api/menu",ct);
    Assert(menu.GetArrayLength() >= 1,"menu");
    var input = new OrderInput("Kiểm thử C#", [new(menu[0].GetProperty("id").GetInt32(),2)]);
    async Task<Guid> Create()
    {
        using var result = await client.PostAsJsonAsync("api/orders",input,ct);
        Assert(result.StatusCode == HttpStatusCode.Created,"POST 201");
        var order = await result.Content.ReadFromJsonAsync<JsonElement>(ct);
        Assert(order.GetProperty("status").GetString()=="Pending" && order.GetProperty("version").GetInt32()==1,"Pending v1");
        return order.GetProperty("id").GetGuid();
    }
    using var bad = await client.PostAsJsonAsync("api/orders",input with { Items=[new(1,0)] },ct);
    Assert(bad.StatusCode==HttpStatusCode.BadRequest,"invalid quantity 400");
    var id = await Create();
    var second = await Create();
    using var cancelled = await client.PostAsync($"api/orders/{second}/cancel",null,ct);
    Assert(cancelled.IsSuccessStatusCode &&
        (await cancelled.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("status").GetString()=="Cancelled","cancel Pending");
    using var stream = await client.GetStreamAsync($"events/orders/{id}",ct);
    using var reader = new StreamReader(stream);
    async Task WaitFor(string status,int version)
    {
        while (await reader.ReadLineAsync(ct) is string line)
        {
            if (!line.StartsWith("data: ")) continue;
            var ev = JsonSerializer.Deserialize<OrderEvent>(line[6..],JsonSerializerOptions.Web)!;
            if (ev.Status!=status) continue;
            Assert(ev.OrderId==id && ev.Version==version,"SSE "+status);
            return;
        }
        throw new EndOfStreamException(status);
    }
    await WaitFor("Preparing",2);
    using var conflict = await client.PostAsync($"api/orders/{id}/cancel",null,ct);
    Assert(conflict.StatusCode==HttpStatusCode.Conflict,"late cancel 409");
    await WaitFor("Ready",3);
    var snapshot = await client.GetFromJsonAsync<JsonElement>($"api/orders/{id}",ct);
    Assert(snapshot.GetProperty("version").GetInt32()==3,"snapshot v3");
}
Console.WriteLine($"{count} checks passed");
