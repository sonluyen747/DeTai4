using DeTai4;
using System.Text.Json;
using System.Text.Json.Serialization;

var builder = WebApplication.CreateBuilder(args);
var connection = builder.Configuration.GetConnectionString("Orders") ?? throw new Exception("Missing Orders connection");
var db = new Store(() => new Npgsql.NpgsqlConnection(connection));
var app = builder.Build();
var accounts = new Accounts(db);
await accounts.ConfigureAdmin(builder.Configuration["ADMIN_PASSWORD"]);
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
app.Use(async (ctx,next) => {
    ctx.Response.Headers.CacheControl="no-store";
    // Browser forms cannot supply this header. Do not enable cross-origin writes.
    if (!HttpMethods.IsGet(ctx.Request.Method) && ctx.Request.Headers["X-Bep-Request"] != "1") {
        await Error(403,"FORBIDDEN","Yêu cầu không hợp lệ.").ExecuteAsync(ctx);
        return;
    }
    await next(ctx);
});
static Account Actor(HttpContext ctx) => (Account)ctx.Items["actor"]!;
static IResult LoginRequired() => Error(401,"LOGIN_REQUIRED","Vui lòng đăng nhập.");
var secure = app.MapGroup("");
secure.AddEndpointFilter(async (context,next) => {
    var ctx = context.HttpContext;
    if (await accounts.Current(ctx) is not { } actor) return LoginRequired();
    ctx.Items["actor"]=actor;
    return await next(context);
});
var admin = secure.MapGroup("/admin");
admin.AddEndpointFilter(async (context,next) => Actor(context.HttpContext).IsAdmin
    ? await next(context) : Error(403,"FORBIDDEN","Chỉ quản trị viên được dùng chức năng này."));

app.MapGet("/auth/me",async Task<IResult> (HttpContext ctx) => Results.Ok(new { account=await accounts.Current(ctx) }));
app.MapPost("/auth/logout",async Task<IResult> (HttpContext ctx) => {
    await accounts.Logout(ctx);
    return Results.Ok(new { ok=true });
});
foreach (var mode in new[]{"login","register"})
{
    app.MapPost("/auth/"+mode,async Task<IResult> (HttpContext ctx) => {
        if (!ctx.Request.HasJsonContentType()) return Invalid();
        var input=await ctx.Request.ReadFromJsonAsync<Credentials>(options,ctx.RequestAborted);
        var account=await accounts.Authenticate(ctx,input,mode=="register");
        if (account is not null) return Results.Json(account);
        return mode=="register"
            ? Error(400,"INVALID_ACCOUNT","Tên đã dùng hoặc không hợp lệ. Kiểm tra lại tên và mật khẩu.")
            : Error(401,"BAD_LOGIN","Tên đăng nhập hoặc mật khẩu chưa đúng.");
    });
}
admin.MapGet("/menu",async () => Json((await db.Read(
    "SELECT coalesce(json_agg(m ORDER BY id),'[]')::text FROM menu_items m"))!));
async Task<IResult> SaveDish(HttpContext ctx,int? id)
{
    if (!ctx.Request.HasJsonContentType()) return Invalid();
    var dish=await ctx.Request.ReadFromJsonAsync<Dish>(options,ctx.RequestAborted);
    if (dish is null || !dish.Valid()) return Error(400,"INVALID_DISH","Vui lòng kiểm tra thông tin món và giá.");
    var values=new object[]{dish.Name!.Trim(),dish.Description!.Trim(),dish.Category!.Trim(),dish.Price,dish.Available};
    var result=id is null ? await db.Read("""
        INSERT INTO menu_items(id,name,description,category,price,available,icon)
        VALUES(nextval('menu_ids'),@p0,@p1,@p2,@p3,@p4,'🍽️') RETURNING id::text
        """,values) : await db.Read("""
        UPDATE menu_items SET name=@p0,description=@p1,category=@p2,price=@p3,available=@p4
        WHERE id=@p5 RETURNING id::text
        """,[..values,id.Value]);
    return result is null ? Error(404,"NOT_FOUND","Không tìm thấy món.") : Results.Json(new { id=int.Parse(result) });
}
admin.MapPost("/menu",async Task<IResult> (HttpContext ctx) => await SaveDish(ctx,null));
admin.MapPut("/menu/{id:int}",(int id,HttpContext ctx) => SaveDish(ctx,id));

app.MapGet("/health",async () => Results.Ok(new { ok = await db.Read("SELECT 'ok'::text") == "ok" }));
app.MapGet("/menu",async () => Json((await db.Read(Store.Menu))!));
secure.MapGet("/orders",async Task<IResult> (HttpContext ctx) => Json((await db.Read(Store.List,Actor(ctx).IsAdmin,Actor(ctx).Id))!));
secure.MapGet("/orders/{id}",async (string id,HttpContext ctx) => {
    if (!Guid.TryParseExact(id,"D",out var key)) return Invalid();
    return await db.Read(Store.Detail,key,Actor(ctx).IsAdmin,Actor(ctx).Id) is string json ? Json(json) : Missing();
});
secure.MapPost("/orders",async Task<IResult> (HttpContext ctx) => {
    if (!ctx.Request.HasJsonContentType()) return Invalid();
    var data = await ctx.Request.ReadFromJsonAsync<OrderInput>(options,ctx.RequestAborted);
    if (data is null || await db.Create(data,Actor(ctx).Id) is not { } order) return Invalid();
    app.Logger.LogInformation("Created {OrderId} Pending",order.Id);
    ctx.Response.Headers.Location = "/orders/" + order.Id;
    return Json(order.Json,201);
});
secure.MapPost("/orders/{id}/cancel",async (string id,HttpContext ctx) => {
    if (!Guid.TryParseExact(id,"D",out var key)) return Invalid();
    var changed = await db.Change(key,"Cancelled",Actor(ctx).IsAdmin ? null : Actor(ctx).Id);
    var json = await db.Read(Store.Detail,key,Actor(ctx).IsAdmin,Actor(ctx).Id);
    if (json is null) return Missing();
    if (!changed) return Error(409,"CANNOT_CANCEL","Chỉ có thể hủy đơn đang chờ.");
    app.Logger.LogInformation("Cancelled {OrderId}",key);
    return Json(json);
});
app.MapFallback(() => Missing());
app.Run();
