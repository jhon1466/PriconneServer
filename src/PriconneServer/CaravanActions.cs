using System.Text.Json.Nodes;
using PriconneServer.Data;

namespace PriconneServer;

/// <summary>
/// Caravan (minijuego de tablero): persiste posición/turno y aplica recompensas de
/// platos (dish_use) y compras de casilla (shop_block_buy). El tablero completo
/// (dados/casillas) es un sistema grande; aquí cubrimos estado + recompensas.
/// </summary>
internal static class CaravanActions
{
    public static bool Handles(string path) => path is
        "caravan/move" or "caravan/progress_turn" or "caravan/dish_use"
        or "caravan/shop_block_buy" or "caravan/dice_roll";

    public static async Task<string> HandleAsync(
        string path, long viewerId, JsonObject req, string seedDir,
        AccountService accounts, StateStore state, ILogger log)
    {
        int season = GetInt(req, "season_id");

        // Persistir posición/turno y acumular monedas de caravan al moverse.
        if (path is "caravan/move" or "caravan/progress_turn")
            await state.MutateAsync(viewerId, doc =>
            {
                var cv = doc["_caravan"]?.AsObject() ?? new JsonObject();
                var s = cv[season.ToString()]?.AsObject() ?? new JsonObject();
                if (path == "caravan/move" && req["block_id_list"]?.AsArray() is { Count: > 0 } bl)
                {
                    s["block_id"] = bl[^1]!.GetValue<long>();          // última casilla del recorrido
                    // +monedas por cada casilla recorrida (aprox: 150 por casilla)
                    long gained = bl.Count * 150L;
                    s["coins"] = (s["coins"]?.GetValue<long>() ?? 0) + gained;
                }
                if (path == "caravan/progress_turn")
                    s["turn"] = (s["turn"]?.GetValue<int>() ?? 0) + 1;
                cv[season.ToString()] = s;
                doc["_caravan"] = cv;
            });

        // Aplicar recompensas (platos / compras de casilla)
        var seed = JsonHelpers.LoadSeed(seedDir, path);
        var data = seed?["data"]?.AsObject() is { } sd ? (JsonObject)sd.DeepClone() : new JsonObject();
        if (path == "caravan/dish_use")
            await RewardApplier.Apply(data["sub_reward_list"]?.AsArray(), viewerId, accounts, state, log);
        if (path == "caravan/shop_block_buy")
            await RewardApplier.Apply(data["purchase_list"]?.AsArray(), viewerId, accounts, state, log);

        log.LogInformation("caravan {Path} (season {S})", path, season);
        return Envelope(viewerId, data);
    }

    /// <summary>Refleja en caravan/top la posición/turno persistidos.</summary>
    public static async Task OverlayTop(JsonObject root, long viewerId, StateStore state)
    {
        var doc = await state.GetAsync(viewerId);
        if (doc["_caravan"]?.AsObject() is not { } cv) return;
        if (root["data"]?.AsObject() is not { } data) return;
        int season = data["season_id"]?.GetValue<int>() ?? 0;
        if (cv[season.ToString()]?.AsObject() is not { } s) return;
        if (s["block_id"] is { } b) data["block_id"] = b.GetValue<long>();
        if (s["turn"] is { } t) data["turn"] = t.GetValue<int>();
        // sumar monedas acumuladas al stock de la moneda de caravan (type 21).
        if (s["coins"]?.GetValue<long>() is { } coins && coins > 0
            && data["caravan_item_list"]?.AsArray() is { } items)
            foreach (var it in items)
                if (it?.AsObject() is { } io && (io["type"]?.GetValue<int>() ?? 0) == 21)
                {
                    io["stock"] = (io["stock"]?.GetValue<long>() ?? 0) + coins;
                    break;
                }
    }

    private static int GetInt(JsonObject o, string k)
    {
        var v = o[k]; if (v is null) return 0;
        try { return v.GetValue<int>(); } catch { return int.TryParse(v.ToString(), out var n) ? n : 0; }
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
