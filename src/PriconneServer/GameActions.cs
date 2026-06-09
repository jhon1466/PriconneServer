using System.Text.Json.Nodes;
using PriconneServer.Data;

namespace PriconneServer;

/// <summary>
/// Handlers de acciones de escritura del juego: mutan el documento de estado
/// (StateStore) para que los cambios persistan, y devuelven una respuesta válida.
/// </summary>
internal static class GameActions
{
    /// <summary>Paths de acción de unidad que esta clase sabe persistir.</summary>
    public static readonly HashSet<string> UnitPaths = new()
    {
        "unit/multi_equip", "unit/automatic_enhance", "unit/multi_automatic_enhance",
        "unit/free_automatic_enhance", "unit/multi_evolution", "equipment/multi_enhance_unique",
    };

    public static bool Handles(string path) =>
        path == "item/sell" || path == "emblem/change"
        || path == "my_page/register_my_page" || path == "unit/unlock_unit"
        || UnitPaths.Contains(path);

    public static async Task<string> HandleAsync(
        string path, long viewerId, string reqJson, string seedDir,
        StateStore state, MasterService master, ILogger log)
    {
        var req = ParseObj(reqJson);
        if (path == "item/sell")
            return await HandleItemSell(viewerId, req, seedDir, state);
        if (path == "emblem/change")
            return await HandleEmblemChange(viewerId, req, state);
        if (path == "my_page/register_my_page")
            return await HandleMyPage(viewerId, req, state);
        if (path == "unit/unlock_unit")
            return await HandleUnlockUnit(viewerId, req, state, master, log);
        return await HandleUnitAction(path, viewerId, req, seedDir, state, master, log);
    }

    // ---- Desbloquear/reclutar un personaje (vía fragmentos de memoria) ----
    // PROTECCIÓN: añadir personajes nuevos rompe la cuenta (muro del cliente: cuelgue al
    // recargar). Por seguridad, NO se añade — se devuelve éxito para que el juego no marque
    // error, pero el estado no cambia, así nunca se bloquea la cuenta.
    private static Task<string> HandleUnlockUnit(
        long viewerId, JsonObject req, StateStore state, MasterService master, ILogger log)
    {
        int unitId = GetInt(req, "unit_id");
        log.LogInformation("unlock_unit {Unit} IGNORADO (protección anti-bloqueo)", unitId);
        return Task.FromResult(Envelope(viewerId, new JsonObject()));
    }

    // ---- Guardar los personajes/decoración del lobby (My Page) ----
    private static async Task<string> HandleMyPage(long viewerId, JsonObject req, StateStore state)
    {
        await state.MutateAsync(viewerId, doc =>
        {
            if (req["my_page_info"]?.AsArray() is { } info)
            {
                doc["my_page"] = (JsonArray)info.DeepClone();
                doc["my_page_exists"] = 1;
            }
        });
        return Envelope(viewerId, new JsonObject());
    }

    // ---- Cambiar emblema ----
    private static async Task<string> HandleEmblemChange(long viewerId, JsonObject req, StateStore state)
    {
        int emblemId = GetInt(req, "emblem_id");
        await state.MutateAsync(viewerId, doc =>
        {
            if (doc["user_info"]?["emblem"]?.AsObject() is { } em && emblemId > 0)
                em["emblem_id"] = emblemId;
        });
        return Envelope(viewerId, new JsonObject { ["emblem_id"] = emblemId });
    }

    // ---- Unidad: equipar, mejorar (nivel/rank/skills), evolución, equipo único ----
    private static async Task<string> HandleUnitAction(
        string path, long viewerId, JsonObject req, string seedDir, StateStore state, MasterService master, ILogger log)
    {
        // Objetivos: un unit_id, o varios en enhance_list (multi_automatic_enhance).
        var targets = new List<(int unitId, JsonObject ctx)>();
        if (req["enhance_list"]?.AsArray() is { } el)
        {
            foreach (var e in el)
                if (e?.AsObject() is { } eo) targets.Add((GetInt(eo, "unit_id"), eo));
        }
        else
        {
            targets.Add((GetInt(req, "unit_id"), req));
        }

        JsonObject? lastMutated = null;
        await state.MutateAsync(viewerId, doc =>
        {
            if (doc["unit_list"]?.AsArray() is not { } units) return;
            foreach (var (unitId, ctx) in targets)
            {
                if (unitId <= 0) continue;
                foreach (var u in units)
                    if (u?.AsObject() is { } uo && GetInt(uo, "id") == unitId)
                    {
                        ApplyUnitMutation(path, uo, ctx, master);
                        lastMutated = uo;
                        break;
                    }
            }
        });
        log.LogInformation("persistido {Path} ({N} unidades: {Ids})", path, targets.Count,
            string.Join(",", targets.Select(t => t.unitId)));

        var seed = JsonHelpers.LoadSeed(seedDir, path);
        JsonObject data = seed?["data"]?.AsObject() is { } sd ? (JsonObject)sd.DeepClone() : new JsonObject();
        if (lastMutated is not null)
        {
            var clone = (JsonObject)lastMutated.DeepClone();
            if (data["unit_data"] is not null) data["unit_data"] = clone;
            else if (data["unit_data_list"] is not null) data["unit_data_list"] = new JsonArray(clone);
            else data["unit_data"] = clone;
        }
        return Envelope(viewerId, data);
    }

    private static void ApplyUnitMutation(string path, JsonObject u, JsonObject req, MasterService master)
    {
        switch (path)
        {
            case "unit/automatic_enhance":
            case "unit/multi_automatic_enhance":
            case "unit/free_automatic_enhance":
                // Mejora REAL: rank máx, nivel alto, equipo equipado, skills al nivel.
                int uid = GetInt(u, "id");
                int maxPromo = master.GetMaxPromotion(uid);
                var equip6 = maxPromo > 0 ? master.GetPromotionEquip(uid, maxPromo) : Array.Empty<long>();
                var (maxLevel, maxExp) = master.GetMaxUnitLevel();
                int maxEnh = master.GetMaxEquipEnhance(maxPromo);
                if (maxEnh <= 0) maxEnh = 5;   // tope universal de mejora de equipo
                GameLogic.EnhanceUnit(u, maxPromo, equip6, maxLevel, maxExp, maxEnh);
                break;

            case "unit/multi_equip":
                // Equipar los slots indicados.
                if (req["equip_slot_num_list"]?.AsArray() is { } slots
                    && u["equip_slot"]?.AsArray() is { } eq)
                    foreach (var s in slots)
                    {
                        int n = s?.GetValue<int>() ?? 0;
                        if (n >= 1 && n <= eq.Count && eq[n - 1]?.AsObject() is { } slot)
                            slot["is_slot"] = 1;
                    }
                break;

            case "unit/multi_evolution":
                int after = GetInt(req, "after_rarity");
                if (after > 0) u["unit_rarity"] = after;
                break;

            case "equipment/multi_enhance_unique":
                int slotNum = GetInt(req, "equip_slot_num");
                int afterRank = GetInt(req, "after_rank");
                if (u["unique_equip_slot"]?.AsArray() is { } ue
                    && slotNum >= 1 && slotNum <= ue.Count
                    && ue[slotNum - 1]?.AsObject() is { } us)
                {
                    if (afterRank > 0) us["rank"] = afterRank;
                    us["is_slot"] = 1;
                }
                break;
        }
    }

    // ---- Vender items: descontar stock ----
    private static async Task<string> HandleItemSell(
        long viewerId, JsonObject req, string seedDir, StateStore state)
    {
        int itemId = GetInt(req, "item_id");
        int itemType = GetInt(req, "item_type");
        int sellNum = GetInt(req, "item_num");

        var doc = await state.GetAsync(viewerId);
        JsonObject? mutated = null;
        if (doc["item_list"]?.AsArray() is { } items)
            foreach (var it in items)
                if (it?.AsObject() is { } io && GetInt(io, "id") == itemId && GetInt(io, "type") == itemType)
                {
                    int cur = GetInt(io, "stock");
                    io["stock"] = Math.Max(0, cur - sellNum);
                    mutated = io;
                    break;
                }
        await state.SaveAsync(viewerId, doc);

        var seed = JsonHelpers.LoadSeed(seedDir, "item/sell");
        JsonObject data = seed?["data"]?.AsObject() is { } sd ? (JsonObject)sd.DeepClone() : new JsonObject();
        if (mutated is not null)
            data["item_list"] = new JsonArray((JsonObject)mutated.DeepClone());
        return Envelope(viewerId, data);
    }

    // ---- helpers ----
    private static JsonObject ParseObj(string json)
    {
        try { return JsonNode.Parse(json)?.AsObject() ?? new JsonObject(); }
        catch { return new JsonObject(); }
    }

    private static int GetInt(JsonObject o, string key)
    {
        var v = o[key];
        if (v is null) return 0;
        try { return v.GetValue<int>(); }
        catch { return int.TryParse(v.ToString(), out var n) ? n : 0; }
    }

    private static string Envelope(long viewerId, JsonObject data) => new JsonObject
    {
        ["data_headers"] = new JsonObject
        {
            ["result_code"] = 1,
            ["sid"] = "",
            ["servertime"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            ["viewer_id"] = viewerId,
        },
        ["data"] = data,
    }.ToJsonString();
}
