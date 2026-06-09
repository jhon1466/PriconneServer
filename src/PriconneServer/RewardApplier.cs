using System.Text.Json.Nodes;
using PriconneServer.Data;

namespace PriconneServer;

/// <summary>
/// Aplica una lista de recompensas [{type,id,count}] al estado: oro/jewels/stamina van a
/// Account; items van al inventario del state doc. Reutilizado por misiones, daily, etc.
/// </summary>
internal static class RewardApplier
{
    public static async Task Apply(JsonArray? rewards, long viewerId, AccountService accounts, StateStore state, ILogger log)
    {
        if (rewards is null || rewards.Count == 0) return;

        long addGold = 0, addJewel = 0, addStamina = 0;
        var items = new List<(int id, int type, long count)>();

        foreach (var r in rewards)
        {
            if (r?.AsObject() is not { } o) continue;
            int type = o["type"]?.GetValue<int>() ?? 2;
            int id = o["id"]?.GetValue<int>() ?? 0;
            long count = o["count"]?.GetValue<long>() ?? 0;
            switch (type)
            {
                case 8: addJewel += count; break;
                case 11: case 12: addGold += count; break;
                case 6: addStamina += count; break;
                case 2: if (id > 0) items.Add((id, 2, count)); break;  // solo items normales al inventario
                case 1: break;                       // unidad -> omitir (cuelga el home)
                default: break;                       // equipo(4)/ex-equip(18)/etc -> omitir (no van en item_list)
            }
        }

        if (items.Count > 0)
            await state.MutateAsync(viewerId, doc =>
            {
                if (doc["item_list"]?.AsArray() is not { } list) return;
                foreach (var (id, type, count) in items)
                {
                    bool found = false;
                    foreach (var it in list)
                        if (it?.AsObject() is { } io
                            && (io["id"]?.GetValue<int>() ?? 0) == id && (io["type"]?.GetValue<int>() ?? 0) == type)
                        {
                            io["stock"] = (io["stock"]?.GetValue<long>() ?? 0) + count;
                            found = true; break;
                        }
                    if (!found)
                        list.Add(new JsonObject { ["type"] = type, ["id"] = id, ["stock"] = count });
                }
            });

        if (addGold > 0 || addJewel > 0 || addStamina > 0)
            await accounts.UpdateAsync(viewerId, a =>
            {
                a.Gold += addGold;
                a.FreeJewel += addJewel;
                a.Stamina = Math.Min(a.MaxStamina, a.Stamina + (int)addStamina);
            });

        log.LogInformation("rewards aplicados: {N} (+{G} oro +{J} jewels)", rewards.Count, addGold, addJewel);
    }
}
