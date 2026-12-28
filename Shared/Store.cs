using System.Data.Common;
using System.Text.Json;

namespace DeTai4;

public record Line(int MenuItemId, int Quantity);
public record OrderInput(string? CustomerName, Line?[]? Items)
{
    public bool Valid() =>
        CustomerName?.Trim().Length is >= 1 and <= 100 &&
        !CustomerName.Contains('\0') &&
        Items is { Length: >= 1 and <= 50 } &&
        Items.All(i => i is { MenuItemId: > 0, Quantity: >= 1 and <= 99 }) &&
        Items.Select(i => i!.MenuItemId).Distinct().Count() == Items.Length;
}

public record OrderEvent(Guid EventId, Guid OrderId, string Status, int Version, DateTime OccurredAt)
{
    public bool Valid() => EventId != Guid.Empty && OrderId != Guid.Empty && OccurredAt != default &&
        (Status, Version) is ("Pending", 1) or ("Preparing", 2) or ("Cancelled", 2) or ("Ready", 3);
}

public class Store(Func<DbConnection> factory)
{
    public async Task<DbConnection> Open()
    {
        var db = factory();
        try { await db.OpenAsync(); return db; }
        catch { await db.DisposeAsync(); throw; }
    }

    public static DbCommand Sql(DbConnection db, DbTransaction? tx, string sql, params object[] values)
    {
        var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var value in values)
        {
            var p = cmd.CreateParameter();
            p.ParameterName = "p" + cmd.Parameters.Count;
            p.Value = value;
            cmd.Parameters.Add(p);
        }
        return cmd;
    }

    public async Task<string?> Read(string sql, params object[] args)
    {
        await using var db = await Open();
        await using var cmd = Sql(db, null, sql, args);
        return await cmd.ExecuteScalarAsync() as string;
    }

    public const string Menu = """
        SELECT coalesce(json_agg(m ORDER BY id),'[]')::text FROM menu_items m WHERE available
        """;
    public const string List = """
        SELECT coalesce(json_agg(s ORDER BY s."createdAt" DESC,s.id DESC),'[]')::text
        FROM (SELECT id,customer_name AS "customerName",status,version,created_at AS "createdAt"
              FROM orders WHERE (@p0 OR account_id=@p1) ORDER BY created_at DESC,id DESC LIMIT 200) s
        """;
    public const string Detail = """
        SELECT json_build_object('id',o.id,'customerName',o.customer_name,'status',o.status,
            'version',o.version,'createdAt',o.created_at,'updatedAt',o.updated_at,
            'items',json_agg(json_build_object('menuItemId',i.menu_item_id,'name',i.name,
            'unitPrice',i.unit_price,'quantity',i.quantity) ORDER BY i.menu_item_id),
            'total',sum(i.quantity::bigint*i.unit_price))::text
        FROM orders o JOIN order_items i ON i.order_id=o.id WHERE o.id=@p0 AND (@p1 OR o.account_id=@p2) GROUP BY o.id
        """;

    static async Task Record(DbConnection db, DbTransaction tx, Guid id)
    {
        await using var cmd = Sql(db, tx, """
            INSERT INTO outbox_events(event_id,order_id,status,version,occurred_at)
            SELECT @p0,id,status,version,updated_at FROM orders WHERE id=@p1
            """, Guid.NewGuid(), id);
        if (await cmd.ExecuteNonQueryAsync() != 1) throw new InvalidOperationException("Missing order");
    }

    public async Task<(Guid Id,string Json)?> Create(OrderInput input, Guid owner)
    {
        if (!input.Valid()) return null;
        await using var db = await Open();
        await using var tx = await db.BeginTransactionAsync();
        var id = Guid.NewGuid();
        await using var insert = Sql(db, tx, """
            INSERT INTO orders(id,customer_name,status,version,account_id) VALUES(@p0,@p1,'Pending',1,@p2)
            """, id, input.CustomerName!.Trim(), owner);
        await insert.ExecuteNonQueryAsync();
        foreach (var line in input.Items!)
        {
            await using var item = Sql(db, tx, """
                INSERT INTO order_items(order_id,menu_item_id,name,unit_price,quantity)
                SELECT @p0,id,name,price,@p1 FROM menu_items WHERE id=@p2 AND available FOR SHARE
                """, id, line!.Quantity, line.MenuItemId);
            if (await item.ExecuteNonQueryAsync() != 1) return null; // disposal rolls back
        }
        await Record(db, tx, id);
        await using var detail = Sql(db, tx, Detail, id, false, owner);
        var json = (string)(await detail.ExecuteScalarAsync())!;
        await tx.CommitAsync();
        return (id, json);
    }

    public async Task<bool> Change(Guid id, string next, Guid? owner = null)
    {
        var expected = next switch {
            "Ready" => "Preparing",
            "Preparing" or "Cancelled" => "Pending",
            _ => throw new ArgumentException(nameof(next))
        };
        await using var db = await Open();
        await using var tx = await db.BeginTransactionAsync();
        await using var update = Sql(db, tx, """
            UPDATE orders SET status=@p0,version=version+1,updated_at=clock_timestamp(),
              preparing_at=CASE WHEN @p0='Preparing' THEN clock_timestamp() ELSE preparing_at END
            WHERE id=@p1 AND status=@p2 AND (@p3 OR account_id=@p4)
            """, next,id,expected,owner is null,owner ?? Guid.Empty);
        if (await update.ExecuteNonQueryAsync() == 0) return false;
        await Record(db,tx,id);
        await tx.CommitAsync();
        return true;
    }

    public async Task<(string Status,double Elapsed)> State(Guid id)
    {
        await using var db = await Open();
        await using var cmd = Sql(db,null, """
            SELECT status,coalesce(extract(epoch from clock_timestamp()-preparing_at)*1000,0)::float8
            FROM orders WHERE id=@p0
            """,id);
        await using var row = await cmd.ExecuteReaderAsync();
        if (!await row.ReadAsync()) throw new InvalidDataException("Missing order");
        return (row.GetString(0),row.GetDouble(1));
    }

    public async Task<bool> Relay(Func<OrderEvent,Task> send, CancellationToken ct)
    {
        await using var db = await Open();
        await using var tx = await db.BeginTransactionAsync(ct);
        await using var query = Sql(db,tx, """
            SELECT event_id,order_id,status,version,occurred_at FROM outbox_events
            WHERE published_at IS NULL ORDER BY sequence LIMIT 1 FOR UPDATE
            """);
        OrderEvent ev;
        await using (var reader = await query.ExecuteReaderAsync(ct))
        {
            if (!await reader.ReadAsync(ct)) return false;
            ev = new(reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2),
                     reader.GetInt32(3), reader.GetDateTime(4));
        }
        await send(ev);
        await using var mark = Sql(db,tx,
            "UPDATE outbox_events SET published_at=clock_timestamp() WHERE event_id=@p0", ev.EventId);
        await mark.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
        return true;
    }
}
