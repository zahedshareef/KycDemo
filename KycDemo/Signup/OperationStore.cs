using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace KycDemo.Signup;

// One signup request and where it is in its journey (one row in the Operations table).
// Status: Pending -> Sent -> Processing -> Completed / Failed
public record Operation(Guid Id, string IdempotencyKey, string Name, DateTime CreatedAt, string Status,
                        string? Result = null, int? HttpCode = null, DateTime? CompletedAt = null);

// Reads and writes operations in SQL Server.
// Still a singleton: each method creates its own short-lived DbContext from the factory.
public class OperationStore(IDbContextFactory<KycDbContext> dbFactory)
{
    // Creates a new operation, or finds the existing one if this key was used before.
    // IsNew = false means "this is a retry, don't process it again".
    public async Task<(Guid Id, bool IsNew)> StartAsync(string idempotencyKey, string name)
    {
        await using var db = await dbFactory.CreateDbContextAsync();

        var op = new Operation(Guid.NewGuid(), idempotencyKey, name, DateTime.UtcNow, "Pending");
        db.Operations.Add(op);

        try
        {
            await db.SaveChangesAsync();   // INSERT INTO Operations ...
            return (op.Id, true);
        }
        catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: 2601 or 2627 })
        {
            // The unique index refused it: this key already exists, so it's a retry.
            var existingId = await db.Operations
                .Where(o => o.IdempotencyKey == idempotencyKey)
                .Select(o => o.Id)
                .FirstAsync();
            return (existingId, false);
        }
    }

    // Read one operation (null if the id is unknown)
    public async Task<Operation?> GetAsync(Guid id)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        return await db.Operations.AsNoTracking().FirstOrDefaultAsync(o => o.Id == id);
    }

    // Move an operation to a new status, optionally with a result
    public async Task SetStatusAsync(Guid id, string status, string? result = null)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        await db.Operations
            .Where(o => o.Id == id)
            .ExecuteUpdateAsync(s => s
                .SetProperty(o => o.Status, status)
                .SetProperty(o => o.Result, result));
    }

    // Called by the worker. Only moves Sent -> Processing, so it never overwrites Completed.
    public async Task MarkProcessingAsync(Guid id)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        await db.Operations
            .Where(o => o.Id == id && o.Status == "Sent")
            .ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, "Processing"));
    }

    // Called by the reply consumer. Keeps the FIRST completion time if a duplicate reply arrives.
    public async Task MarkCompletedAsync(Guid id, string result)
    {
        var now = DateTime.UtcNow;
        await using var db = await dbFactory.CreateDbContextAsync();
        await db.Operations
            .Where(o => o.Id == id)
            .ExecuteUpdateAsync(s => s
                .SetProperty(o => o.Status, "Completed")
                .SetProperty(o => o.Result, result)
                .SetProperty(o => o.CompletedAt, o => o.CompletedAt ?? now));
    }

    // Called by the endpoint: remember what the customer got back first (200 or 202)
    public async Task SetHttpCodeAsync(Guid id, int code)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        await db.Operations
            .Where(o => o.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(o => o.HttpCode, code));
    }

    // All operations, newest first (for the dashboard)
    public async Task<List<Operation>> AllAsync()
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        return await db.Operations
            .AsNoTracking()
            .OrderByDescending(o => o.CreatedAt)
            .ToListAsync();
    }
}