using Microsoft.EntityFrameworkCore;

namespace PriconneServer.Data;

/// <summary>
/// Estado persistente de los jugadores. Dos tablas:
/// - Accounts: escalares (oro, jewels, nombre, stamina...).
/// - States: documento JSON con el estado mutable completo (el "data" de load/index).
/// </summary>
public sealed class UserDb(DbContextOptions<UserDb> options) : DbContext(options)
{
    public DbSet<Account> Accounts => Set<Account>();
    public DbSet<AccountState> States => Set<AccountState>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Account>().HasKey(a => a.ViewerId);
        b.Entity<Account>().HasIndex(a => a.Udid).IsUnique();
        b.Entity<AccountState>().HasKey(s => s.ViewerId);
    }
}

/// <summary>Una cuenta de jugador (campos escalares).</summary>
public sealed class Account
{
    public long ViewerId { get; set; }
    public string Udid { get; set; } = "";
    public string Name { get; set; } = "Player";
    public string Comment { get; set; } = "";
    public int TeamLevel { get; set; } = 1;
    public long TeamExp { get; set; }
    public long Gold { get; set; } = 100000;
    public long FreeJewel { get; set; } = 15000;
    public long PaidJewel { get; set; }
    public int Stamina { get; set; } = 999;
    public int MaxStamina { get; set; } = 999;
    public int FavoriteUnitId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime LastLogin { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// Estado mutable completo de la cuenta (el "data" de load/index) como documento JSON.
/// Cada acción del juego parchea este documento y persiste.
/// </summary>
public sealed class AccountState
{
    public long ViewerId { get; set; }
    public string DataJson { get; set; } = "{}";
}
