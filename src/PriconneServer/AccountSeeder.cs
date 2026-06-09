using System.Text.Json.Nodes;
using PriconneServer.Data;

namespace PriconneServer;

/// <summary>Crea la cuenta inicial a partir de la semilla load/index capturada (una vez).</summary>
internal static class AccountSeeder
{
    public static void EnsureSeedAccount(UserDb db, string seedDir, ILogger log)
    {
        var seed = JsonHelpers.LoadSeed(seedDir, "load/index");
        if (seed is null) return;

        var data = seed["data"]?.AsObject();
        var ui = data?["user_info"]?.AsObject();
        if (ui is null) return;

        long viewerId = ui["viewer_id"]?.GetValue<long>() ?? 0;
        if (viewerId == 0 || db.Accounts.Any(a => a.ViewerId == viewerId)) return;

        var gold = data!["user_gold"]?.AsObject();
        var jewel = data["user_jewel"]?.AsObject();

        var acc = new Account
        {
            ViewerId = viewerId,
            Udid = "seed",
            Name = ui["user_name"]?.GetValue<string>() ?? "Player",
            Comment = ui["user_comment"]?.GetValue<string>() ?? "",
            TeamLevel = ui["team_level"]?.GetValue<int>() ?? 1,
            TeamExp = ui["team_exp"]?.GetValue<long>() ?? 0,
            Stamina = ui["user_stamina"]?.GetValue<int>() ?? 999,
            MaxStamina = ui["max_stamina"]?.GetValue<int>() ?? 999,
            FavoriteUnitId = ui["favorite_unit_id"]?.GetValue<int>() ?? 0,
            Gold = gold?["gold_id_free"]?.GetValue<long>() ?? 0,
            FreeJewel = jewel?["free_jewel"]?.GetValue<long>() ?? 0,
            PaidJewel = jewel?["paid_jewel"]?.GetValue<long>() ?? 0,
        };
        db.Accounts.Add(acc);
        db.SaveChanges();
        log.LogInformation("Cuenta sembrada: {Name} (viewer {Vid}) lvl {Lvl}", acc.Name, acc.ViewerId, acc.TeamLevel);
    }
}
