using System.Text.Json.Nodes;
using PriconneServer.Data;

namespace PriconneServer;

/// <summary>
/// Mejoras basadas en listas: equipo individual, skills de rol (unit_role) y árbol de
/// talentos de Princess Knight (talent level, talent skill, team skill). Persistente.
/// </summary>
internal static class EnhanceActions
{
    public static bool Handles(string path) => path is
        "equipment/enhance" or "unit_role/enhance"
        or "princess_knight/enhance_talent_level"
        or "princess_knight/enhance_talent_skill"
        or "princess_knight/enhance_team_skill";

    public static async Task<string> HandleAsync(
        string path, long viewerId, JsonObject req, string seedDir, MasterService master, StateStore state, ILogger log)
    {
        await state.MutateAsync(viewerId, doc =>
        {
            switch (path)
            {
                case "equipment/enhance": EnhanceEquip(doc, req, master); break;
                case "unit_role/enhance": EnhanceUnitRole(doc, req); break;
                case "princess_knight/enhance_talent_level": TalentLevel(doc, req); break;
                case "princess_knight/enhance_talent_skill":
                    TalentNodes(doc, req, "talent_skill_last_enhanced_page_node_list"); break;
                case "princess_knight/enhance_team_skill":
                    TalentNodes(doc, req, "team_skill_latest_node"); break;
            }
        });
        log.LogInformation("enhance {Path} aplicado", path);

        var seed = JsonHelpers.LoadSeed(seedDir, path);
        var data = seed?["data"]?.AsObject() is { } sd ? (JsonObject)sd.DeepClone() : new JsonObject();
        return Envelope(viewerId, data);
    }

    /// <summary>equipment/enhance: mejora un slot de equipo de una unidad al máximo (+5).</summary>
    private static void EnhanceEquip(JsonObject doc, JsonObject req, MasterService master)
    {
        int unitId = GetInt(req, "unit_id");
        int slotNum = GetInt(req, "equip_slot_num");
        if (doc["unit_list"]?.AsArray() is not { } units) return;
        foreach (var u in units)
            if (u?.AsObject() is { } uo && GetInt(uo, "id") == unitId
                && uo["equip_slot"]?.AsArray() is { } eq
                && slotNum >= 1 && slotNum <= eq.Count
                && eq[slotNum - 1]?.AsObject() is { } slot)
            {
                int promo = GetInt(uo, "promotion_level");
                int maxEnh = master.GetMaxEquipEnhance(promo);
                if (maxEnh <= 0) maxEnh = 5;
                slot["is_slot"] = 1;
                slot["enhancement_level"] = maxEnh;
                return;
            }
    }

    /// <summary>unit_role/enhance: sube slot_level/enhance_level de los roles indicados.</summary>
    private static void EnhanceUnitRole(JsonObject doc, JsonObject req)
    {
        if (req["enhance_target_list"]?.AsArray() is not { } targets) return;
        if (doc["unit_role_list"]?.AsArray() is not { } roles) return;
        foreach (var t in targets)
        {
            if (t?.AsObject() is not { } to) continue;
            int roleId = GetInt(to, "unit_role_id");
            int slot = GetInt(to, "slot_id");
            int afterSlot = GetInt(to, "after_slot_level");
            int afterEnh = GetInt(to, "after_enhance_level");
            foreach (var r in roles)
                if (r?.AsObject() is { } ro && GetInt(ro, "unit_role_id") == roleId)
                {
                    if (afterSlot > 0) ro[$"slot_level_{slot}"] = afterSlot;
                    ro[$"enhance_level_{slot}"] = afterEnh;
                    break;
                }
        }
    }

    /// <summary>princess_knight/enhance_talent_level: fija total_point por talento.</summary>
    private static void TalentLevel(JsonObject doc, JsonObject req)
    {
        if (req["enhance_info_list"]?.AsArray() is not { } infos) return;
        var pk = doc["princess_knight_info"]?.AsObject();
        var list = pk?["talent_level_info_list"]?.AsArray();
        if (list is null) return;
        foreach (var inf in infos)
        {
            if (inf?.AsObject() is not { } io) continue;
            int talentId = GetInt(io, "talent_id");
            long pts = GetLong(io, "total_point");
            JsonObject? entry = null;
            foreach (var e in list) if (e?.AsObject() is { } eo && GetInt(eo, "talent_id") == talentId) { entry = eo; break; }
            if (entry is null) { entry = new JsonObject { ["talent_id"] = talentId }; list.Add(entry); }
            entry["total_point"] = pts;
        }
    }

    /// <summary>Talent/team skill: actualiza los nodos {node_id, enhance_level} en la lista dada.</summary>
    private static void TalentNodes(JsonObject doc, JsonObject req, string listKey)
    {
        if (req["enhance_node_list"]?.AsArray() is not { } nodes) return;
        var pk = doc["princess_knight_info"]?.AsObject();
        if (pk is null) return;
        var list = pk[listKey]?.AsArray();
        if (list is null) { list = new JsonArray(); pk[listKey] = list; }
        foreach (var n in nodes)
        {
            if (n?.AsObject() is not { } no) continue;
            int nodeId = GetInt(no, "node_id");
            int lvl = GetInt(no, "enhance_level");
            JsonObject? entry = null;
            foreach (var e in list) if (e?.AsObject() is { } eo && GetInt(eo, "node_id") == nodeId) { entry = eo; break; }
            if (entry is null) { entry = new JsonObject { ["node_id"] = nodeId }; list.Add(entry); }
            entry["enhance_level"] = lvl;
        }
    }

    private static int GetInt(JsonObject o, string k)
    {
        var v = o[k]; if (v is null) return 0;
        try { return v.GetValue<int>(); } catch { return int.TryParse(v.ToString(), out var n) ? n : 0; }
    }
    private static long GetLong(JsonObject o, string k)
    {
        var v = o[k]; if (v is null) return 0;
        try { return v.GetValue<long>(); } catch { return long.TryParse(v.ToString(), out var n) ? n : 0; }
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
