using DeTai4;
using System.Text.Json;
using System.Text.Json.Serialization;

var builder = WebApplication.CreateBuilder(args);
var connection = builder.Configuration.GetConnectionString("Orders") ?? throw new Exception("Missing Orders connection");
var db = new Store(() => new Npgsql.NpgsqlConnection(connection));
var app = builder.Build();
var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) {
    NumberHandling = JsonNumberHandling.Strict, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
};
static IResult Error(int status, string code, string message) =>
    Results.Json(new { error = new { code, message } }, statusCode: status);
static IResult Invalid() => Error(400,"INVALID_INPUT","Kiểm tra tên khách, mã món và số lượng từ 1 đến 99.");
static IResult Missing() => Error(404,"NOT_FOUND","Không tìm thấy đơn hàng.");
static IResult Json(string json, int status=200) => Results.Text(json,"application/json",statusCode:status);

app.Use(async (context,next) => {
    try { await next(context); }
    catch (Exception ex) when (!context.Response.HasStarted) {
        app.Logger.LogError(ex,"Request failed {Path}",context.Request.Path);
        await (ex is JsonException or BadHttpRequestException ? Invalid() :
            Error(503,"UNAVAILABLE","Dịch vụ tạm thời gián đoạn.")).ExecuteAsync(context);
    }
});
app.MapGet("/health",async () => Results.Ok(new { ok = await db.Read("SELECT 'ok'::text") == "ok" }));
app.MapGet("/menu",async () => Json((await db.Read(Store.Menu))!));
app.MapGet("/orders",async () => Json((await db.Read(Store.List))!));
app.MapGet("/orders/{id}",async (string id) => {
    if (!Guid.TryParseExact(id,"D",out var key)) return Invalid();
    return await db.Read(Store.Detail,key) is string json ? Json(json) : Missing();
});
app.MapPost("/orders",async (HttpContext ctx) => {
    if (!ctx.Request.HasJsonContentType()) return Invalid();
    var data = await ctx.Request.ReadFromJsonAsync<OrderInput>(options,ctx.RequestAborted);
    if (data is null || await db.Create(data) is not { } order) return Invalid();
    app.Logger.LogInformation("Created {OrderId} Pending",order.Id);
    ctx.Response.Headers.Location = "/orders/" + order.Id;
    return Json(order.Json,201);
});
app.MapPost("/orders/{id}/cancel",async (string id) => {
    if (!Guid.TryParseExact(id,"D",out var key)) return Invalid();
    var changed = await db.Change(key,"Cancelled");
    var json = await db.Read(Store.Detail,key);
    if (json is null) return Missing();
    if (!changed) return Error(409,"CANNOT_CANCEL","Chỉ có thể hủy đơn đang chờ.");
    app.Logger.LogInformation("Cancelled {OrderId}",key);
    return Json(json);
});
app.MapFallback(() => Missing());
app.Run();
