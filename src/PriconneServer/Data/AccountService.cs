using Microsoft.EntityFrameworkCore;

namespace PriconneServer.Data;

/// <summary>Lógica de cuentas: alta por udid y carga de estado.</summary>
public sealed class AccountService(IDbContextFactory<UserDb> dbFactory)
{
    private readonly IDbContextFactory<UserDb> _dbFactory = dbFactory;
    private static long _nextViewerId = 1000001;

    /// <summary>Obtiene la cuenta del udid; la crea con personajes iniciales si no existe.</summary>
    public async Task<Account> GetOrCreateAsync(string udid)
    {
        await using var db = await _dbFactory.CreateDbContextAsync();
        var acc = await db.Accounts.FirstOrDefaultAsync(a => a.Udid == udid);
        if (acc is not null)
        {
            acc.LastLogin = DateTime.UtcNow;
            await db.SaveChangesAsync();
            return acc;
        }

        acc = new Account
        {
            ViewerId = Interlocked.Increment(ref _nextViewerId),
            Udid = udid,
        };
        db.Accounts.Add(acc);
        await db.SaveChangesAsync();
        return acc;
    }

    public async Task<Account?> FindAsync(long viewerId)
    {
        await using var db = await _dbFactory.CreateDbContextAsync();
        return await db.Accounts.FindAsync(viewerId);
    }

    /// <summary>Primera cuenta (el caso típico: una sola cuenta sembrada).</summary>
    public async Task<Account?> GetFirstAsync()
    {
        await using var db = await _dbFactory.CreateDbContextAsync();
        return await db.Accounts.OrderBy(a => a.ViewerId).FirstOrDefaultAsync();
    }

    /// <summary>Aplica cambios de campos editables a una cuenta y guarda.</summary>
    public async Task<bool> UpdateAsync(long viewerId, Action<Account> apply)
    {
        await using var db = await _dbFactory.CreateDbContextAsync();
        var acc = await db.Accounts.FindAsync(viewerId);
        if (acc is null) return false;
        apply(acc);
        await db.SaveChangesAsync();
        return true;
    }
}
