using System.Text.Json.Nodes;
using PriconneServer.Data;

namespace PriconneServer;

/// <summary>
/// Recibir presentes/regalos: entrega el premio (oro/jewels/items) al estado y recuerda
/// lo recibido para que no reaparezca. Persistente.
/// </summary>
internal static class PresentActions
{
    public static bool Handles(string path) =>
        path is "present/receive" or "present/receive_all";

    public static async Task<string> HandleAsync(
        string path, long viewerId, JsonObject req, string seedDir,
        AccountService accounts, StateStore state, ILogger log)
    {
        // presentes disponibles según la semilla
        var presents = JsonHelpers.LoadSeed(seedDir, "present/index")?["data"]?["present_info_list"]?.AsArray()
                       ?? new JsonArray();

        long? onlyId = path == "present/receive" ? JsonHelpers.ExtractLong(req.ToJsonString(), "present_id") : null;

        long addGold = 0, addJewel = 0, addStamina = 0;
        var rewards = new JsonArray();

        await state.MutateAsync(viewerId, doc =>
        {
            var received = doc["_received_presents"]?.AsArray() ?? new JsonArray();
            var recvSet = new HashSet<long>();
            foreach (var r in received) if (r is not null) recvSet.Add(r.GetValue<long>());
            var items = doc["item_list"]?.AsArray();

            foreach (var p in presents)
            {
                if (p?.AsObject() is not { } po) continue;
                long pid = po["present_id"]?.GetValue<long>() ?? 0;
                if (onlyId is not null && pid != onlyId) continue;
                if (recvSet.Contains(pid)) continue;

                int type = po["reward_type"]?.GetValue<int>() ?? 2;
                int rid = po["reward_id"]?.GetValue<int>() ?? 0;
                long cnt = po["reward_count"]?.GetValue<long>() ?? 0;

                switch (type)
                {
                    case 8: addJewel += cnt; break;          // Jewel
                    case 11: case 12: addGold += cnt; break;  // Gold/mana
                    case 6: addStamina += cnt; break;         // Stamina
                    case 1: break;                            // Unit -> omitir (cuelga)
                    default:                                    // Item y demás -> inventario
                        if (items is not null && rid > 0) ShopAddItem(items, rid, type, cnt);
                        break;
                }
                rewards.Add(new JsonObject { ["type"] = type, ["id"] = rid, ["count"] = cnt, ["received"] = cnt });
                received.Add(pid);
                recvSet.Add(pid);
            }
            doc["_received_presents"] = received;
        });

        if (addGold > 0 || addJewel > 0 || addStamina > 0)
            await accounts.UpdateAsync(viewerId, a =>
            {
                a.Gold += addGold;
                a.FreeJewel += addJewel;
                a.Stamina = Math.Min(a.MaxStamina, a.Stamina + (int)addStamina);
            });

        log.LogInformation("present {Path}: {N} premios (+{G} oro +{J} jewels)", path, rewards.Count, addGold, addJewel);

        return Envelope(viewerId, new JsonObject { ["reward_list"] = rewards, ["present_count"] = 0 });
    }

    private static void ShopAddItem(JsonArray items, int id, int type, long delta)
    {
        foreach (var it in items)
            if (it?.AsObject() is { } o
                && (o["id"]?.GetValue<int>() ?? 0) == id && (o["type"]?.GetValue<int>() ?? 0) == type)
            {
                long s = (o["stock"]?.GetValue<long>() ?? 0) + delta;
                o["stock"] = Math.Max(0, s);
                return;
            }
        items.Add(new JsonObject { ["type"] = type, ["id"] = id, ["stock"] = Math.Max(0, delta) });
    }

    private static string Envelope(long viewerId, JsonObject data) => new JsonObject
    {
        ["data_headers"] = new JsonObject
        {
            ["result_code"] = 1, ["sid"] = "",
            ["servertime"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds(), ["viewer_id"] = viewerId,
        },
        ["data"] = data,
    }.ToJsonString();
}
