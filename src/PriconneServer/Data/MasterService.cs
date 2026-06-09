using Dapper;
using Microsoft.Data.Sqlite;

namespace PriconneServer.Data;

/// <summary>Acceso de solo lectura a master.db (datos maestros del juego).</summary>
public sealed class MasterService
{
    private readonly string _conn;
    public bool Available { get; }

    public MasterService(IConfiguration config, ILogger<MasterService> log)
    {
        string? path = config["MasterDbPath"];
        if (string.IsNullOrEmpty(path))
            path = FindUpwards("master.db");

        if (path is not null && File.Exists(path))
        {
            _conn = new SqliteConnectionStringBuilder
            {
                DataSource = path,
                Mode = SqliteOpenMode.ReadOnly,
                Cache = SqliteCacheMode.Shared,
            }.ToString();
            Available = true;
            log.LogInformation("master.db = {Path}", path);
        }
        else
        {
            _conn = "";
            log.LogWarning("master.db no encontrada; funciones dinámicas limitadas.");
        }
    }

    private static string? FindUpwards(string fileName)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            string candidate = Path.Combine(dir.FullName, fileName);
            if (File.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }
        return null;
    }

    /// <summary>Todos los unit_id con su rareza base, ordenados.</summary>
    public List<(int UnitId, int Rarity)> GetAllUnits()
    {
        if (!Available) return new();
        using var con = new SqliteConnection(_conn);
        // Solo unidades coleccionables (excluye NPCs/especiales 19xxxx+).
        return con.Query<(int, int)>(
            "SELECT unit_id, rarity FROM unit_data WHERE unit_id < 190000 ORDER BY unit_id")
            .ToList();
    }

    /// <summary>Recompensas reales de un quest: lista (type,id,num) + team_exp.</summary>
    public (List<(int type, int id, long num)> rewards, int teamExp) GetQuestRewards(int questId)
    {
        var rewards = new List<(int, int, long)>();
        if (!Available) return (rewards, 0);
        using var con = new SqliteConnection(_conn);

        var q = con.QueryFirstOrDefault(
            "SELECT clear_reward_group, team_exp FROM quest_data WHERE quest_id=@q", new { q = questId });
        if (q is null) return (rewards, 0);
        int group = (int)(long)q.clear_reward_group;
        int teamExp = q.team_exp is null ? 0 : (int)(long)q.team_exp;

        var row = con.QueryFirstOrDefault(
            "SELECT * FROM quest_reward_data WHERE reward_group_id=@g", new { g = group });
        if (row is not null)
        {
            var dict = (IDictionary<string, object>)row;
            for (int i = 1; i <= 11; i++)
            {
                if (!dict.TryGetValue($"reward_type_{i}", out var t) || t is null) continue;
                long type = (long)t;
                long id = dict.TryGetValue($"reward_id_{i}", out var idv) && idv != null ? (long)idv : 0;
                long num = dict.TryGetValue($"reward_num_{i}", out var nv) && nv != null ? (long)nv : 0;
                if (type > 0 && id > 0) rewards.Add(((int)type, (int)id, num));
            }
        }
        return (rewards, teamExp);
    }

    /// <summary>exchange_id (puntos de gacha) de un gacha; 0 si no aplica.</summary>
    public int GetGachaExchangeId(int gachaId)
    {
        if (!Available) return 0;
        using var con = new SqliteConnection(_conn);
        return con.QueryFirstOrDefault<int?>(
            "SELECT exchange_id FROM gacha_data WHERE gacha_id=@g", new { g = gachaId }) ?? 0;
    }

    /// <summary>Oro real que da un quest: suma drop_gold de sus oleadas (wave_group_data).</summary>
    public long GetQuestGold(int questId)
    {
        if (!Available) return 0;
        using var con = new SqliteConnection(_conn);
        var q = con.QueryFirstOrDefault(
            "SELECT wave_group_id_1, wave_group_id_2, wave_group_id_3 FROM quest_data WHERE quest_id=@q",
            new { q = questId });
        if (q is null) return 0;
        var d = (IDictionary<string, object>)q;
        long total = 0;
        foreach (var key in new[] { "wave_group_id_1", "wave_group_id_2", "wave_group_id_3" })
        {
            if (!d.TryGetValue(key, out var wv) || wv is null) continue;
            long wgid = (long)wv;
            if (wgid <= 0) continue;
            var w = con.QueryFirstOrDefault(
                "SELECT * FROM wave_group_data WHERE wave_group_id=@w", new { w = wgid });
            if (w is null) continue;
            var wd = (IDictionary<string, object>)w;
            for (int i = 1; i <= 5; i++)
                if (wd.TryGetValue($"drop_gold_{i}", out var g) && g is not null)
                    total += (long)g;
        }
        return total;
    }

    /// <summary>Coste de stamina de un quest (0 si no se encuentra).</summary>
    public int GetQuestStamina(int questId)
    {
        if (!Available) return 0;
        using var con = new SqliteConnection(_conn);
        var v = con.QueryFirstOrDefault<int?>(
            "SELECT stamina FROM quest_data WHERE quest_id = @q", new { q = questId });
        return v ?? 0;
    }

    /// <summary>Nivel máximo de unidad y su exp total (de experience_unit).</summary>
    public (int level, long exp) GetMaxUnitLevel()
    {
        if (!Available) return (200, 0);
        using var con = new SqliteConnection(_conn);
        var r = con.QueryFirstOrDefault(
            "SELECT unit_level, total_exp FROM experience_unit ORDER BY unit_level DESC LIMIT 1");
        if (r is null) return (200, 0);
        var d = (IDictionary<string, object>)r;
        return ((int)(long)d["unit_level"], (long)d["total_exp"]);
    }

    /// <summary>Nivel de mejora máximo de equipo para un rango (de equipment_enhance_data).</summary>
    public int GetMaxEquipEnhance(int promotionLevel)
    {
        if (!Available) return 0;
        using var con = new SqliteConnection(_conn);
        return con.QueryFirstOrDefault<int?>(
            "SELECT MAX(equipment_enhance_level) FROM equipment_enhance_data WHERE promotion_level=@p",
            new { p = promotionLevel }) ?? 0;
    }

    /// <summary>Rango (promotion) máximo de una unidad; 0 si no se encuentra.</summary>
    public int GetMaxPromotion(int unitId)
    {
        if (!Available) return 0;
        using var con = new SqliteConnection(_conn);
        return con.QueryFirstOrDefault<int?>(
            "SELECT MAX(promotion_level) FROM unit_promotion WHERE unit_id=@u", new { u = unitId }) ?? 0;
    }

    /// <summary>Rareza máxima de una unidad; 0 si no se encuentra.</summary>
    public int GetMaxRarity(int unitId)
    {
        if (!Available) return 0;
        using var con = new SqliteConnection(_conn);
        return con.QueryFirstOrDefault<int?>(
            "SELECT MAX(rarity) FROM unit_rarity WHERE unit_id=@u", new { u = unitId }) ?? 0;
    }

    /// <summary>Equipo (6 ids) del rango indicado de una unidad.</summary>
    public long[] GetPromotionEquip(int unitId, int promotion)
    {
        if (!Available) return Array.Empty<long>();
        using var con = new SqliteConnection(_conn);
        var r = con.QueryFirstOrDefault(
            "SELECT equip_slot_1,equip_slot_2,equip_slot_3,equip_slot_4,equip_slot_5,equip_slot_6 " +
            "FROM unit_promotion WHERE unit_id=@u AND promotion_level=@p", new { u = unitId, p = promotion });
        if (r is null) return Array.Empty<long>();
        var d = (IDictionary<string, object>)r;
        return new[]
        {
            (long)d["equip_slot_1"], (long)d["equip_slot_2"], (long)d["equip_slot_3"],
            (long)d["equip_slot_4"], (long)d["equip_slot_5"], (long)d["equip_slot_6"],
        };
    }

    /// <summary>Datos reales (skills + equipo por rango) para fabricar unidades válidas.</summary>
    public List<UnitBuild> GetUnitBuilds()
    {
        if (!Available) return new();
        using var con = new SqliteConnection(_conn);

        // skills
        var skills = con.Query(
            "SELECT unit_id, union_burst, main_skill_1, main_skill_2, ex_skill_1 FROM unit_skill_data")
            .ToDictionary(r => (int)(long)r.unit_id, r => r);

        // equipo del rango 1 (estado de unidad recién obtenida; el más seguro)
        var promo = new Dictionary<int, dynamic>();
        foreach (var r in con.Query(
            "SELECT unit_id, promotion_level, equip_slot_1, equip_slot_2, equip_slot_3, " +
            "equip_slot_4, equip_slot_5, equip_slot_6 FROM unit_promotion ORDER BY promotion_level DESC"))
            promo[(int)(long)r.unit_id] = r; // DESC + sobrescribir => queda el rango 1 (mínimo)

        var result = new List<UnitBuild>();
        foreach (var (unitId, baseRarity) in GetAllUnits())
        {
            if (!skills.TryGetValue(unitId, out var s) || !promo.TryGetValue(unitId, out var p))
                continue;
            var b = new UnitBuild
            {
                UnitId = unitId,
                Rarity = baseRarity > 0 ? baseRarity : 1,
                PromotionLevel = (int)(long)p.promotion_level,
                UnionBurst = (long)s.union_burst,
                MainSkill1 = (long)s.main_skill_1,
                MainSkill2 = (long)s.main_skill_2,
                ExSkill1 = (long)s.ex_skill_1,
                EquipIds = new[]
                {
                    (long)p.equip_slot_1, (long)p.equip_slot_2, (long)p.equip_slot_3,
                    (long)p.equip_slot_4, (long)p.equip_slot_5, (long)p.equip_slot_6,
                },
            };
            result.Add(b);
        }
        return result;
    }
}

public sealed class UnitBuild
{
    public int UnitId { get; set; }
    public int Rarity { get; set; }
    public int PromotionLevel { get; set; }
    public long UnionBurst { get; set; }
    public long MainSkill1 { get; set; }
    public long MainSkill2 { get; set; }
    public long ExSkill1 { get; set; }
    public long[] EquipIds { get; set; } = Array.Empty<long>();
}
