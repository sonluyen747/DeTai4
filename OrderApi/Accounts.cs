using DeTai4;
using Microsoft.AspNetCore.Identity;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

record Account(Guid Id, string Username, bool IsAdmin);
record Credentials(string? Username, string? Password);

sealed class Accounts(Store db)
{
    public const string Cookie = "bep_session";
    readonly PasswordHasher<string> hasher = new();
    static string Digest(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    public async Task ConfigureAdmin(string? password)
    {
        if (string.IsNullOrEmpty(password)) return;
        if (password.Length is < 10 or > 128) throw new Exception("ADMIN_PASSWORD must be 10–128 characters.");
        var existing = await db.Read("SELECT password_hash FROM accounts WHERE username='admin' AND is_admin");
        if (existing != null && hasher.VerifyHashedPassword("admin",existing,password)==PasswordVerificationResult.Success)
            return;
        await db.Read("""
            WITH changed AS (
                INSERT INTO accounts(id,username,password_hash,is_admin) VALUES(@p0,'admin',@p1,true)
                ON CONFLICT(username) DO UPDATE SET password_hash=excluded.password_hash WHERE accounts.is_admin
                RETURNING id
            )
            DELETE FROM sessions WHERE account_id IN (SELECT id FROM changed)
            """, Guid.NewGuid(),hasher.HashPassword("admin",password));
    }

    public async Task<Account?> Current(HttpContext ctx)
    {
        if (ctx.Request.Cookies[Cookie] is not { Length:64 } token) return null;
        await using var conn = await db.Open();
        await using var cmd = Store.Sql(conn,null,"""
            SELECT a.id,a.username,a.is_admin FROM accounts a JOIN sessions s ON a.id=s.account_id
            WHERE s.token_hash=@p0 AND s.expires_at>now()
            """,Digest(token));
        await using var row = await cmd.ExecuteReaderAsync();
        return await row.ReadAsync() ? new(row.GetGuid(0),row.GetString(1),row.GetBoolean(2)) : null;
    }

    public async Task Logout(HttpContext ctx)
    {
        if (ctx.Request.Cookies[Cookie] is string token)
            await db.Read("DELETE FROM sessions WHERE token_hash=@p0",Digest(token));
        ctx.Response.Cookies.Delete(Cookie,new CookieOptions { Path="/" });
    }

    public async Task<Account?> Authenticate(HttpContext ctx,Credentials? data,bool register)
    {
        var name = data?.Username?.Trim().ToLowerInvariant();
        if (name is null || !Regex.IsMatch(name,@"\A[a-z0-9_.-]{3,32}\z") ||
            data?.Password is not { Length: >= 8 and <= 128 } password || string.IsNullOrWhiteSpace(password)) return null;
        if (register)
        {
            if (name=="admin") return null;
            var created = await db.Read("""
                INSERT INTO accounts(id,username,password_hash) VALUES(@p0,@p1,@p2)
                ON CONFLICT DO NOTHING RETURNING username
                """,Guid.NewGuid(),name,hasher.HashPassword(name,password));
            if (created is null) return null;
        }
        var hash = await db.Read("SELECT password_hash FROM accounts WHERE username=@p0",name);
        if (hash is null || hasher.VerifyHashedPassword(name,hash,password)==PasswordVerificationResult.Failed)
            return null;
        await Logout(ctx);
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        await db.Read("DELETE FROM sessions WHERE expires_at<=now()");
        await using var conn = await db.Open();
        await using var cmd = Store.Sql(conn,null,"""
            INSERT INTO sessions(token_hash,account_id,expires_at)
            SELECT @p0,id,now()+interval '8 hours' FROM accounts WHERE username=@p1
            RETURNING account_id,(SELECT is_admin FROM accounts WHERE username=@p1)
            """,Digest(token),name);
        await using var row = await cmd.ExecuteReaderAsync();
        if (!await row.ReadAsync()) return null;
        ctx.Response.Cookies.Append(Cookie,token,new CookieOptions {
            HttpOnly=true, Secure=ctx.Request.IsHttps, SameSite=SameSiteMode.Strict,
            Path="/", MaxAge=TimeSpan.FromHours(8)
        });
        return new(row.GetGuid(0),name,row.GetBoolean(1));
    }
}

record Dish(string? Name,string? Description,string? Category,int Price,bool Available)
{
    public bool Valid() => Name?.Trim().Length is >=1 and <=80 &&
        Description?.Trim().Length is >=1 and <=200 && Category?.Trim().Length is >=1 and <=40 &&
        Price is >= 0 and <= 100000000 && !(Name+Description+Category).Contains('\0');
}
