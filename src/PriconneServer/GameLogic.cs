using System.Text.Json.Nodes;
using PriconneServer.Data;

namespace PriconneServer;

/// <summary>Generación dinámica de unidades y resultados de gacha.</summary>
internal static class GameLogic
{
    private static readonly Random Rng = new();

    /// <summary>Construye una entrada de unit_list válida con datos reales de master.db.</summary>
    public static JsonObject BuildUnitEntry(UnitBuild u)
    {
        int level = 1;
        JsonObject Skill(long id) => new()
        {
            ["skill_id"] = id,
            ["skill_level"] = level,
            ["is_revolution_skill"] = false,
        };

        var mainSkills = new JsonArray(Skill(u.MainSkill1));
        if (u.MainSkill2 > 0) mainSkills.Add(Skill(u.MainSkill2));

        var equip = new JsonArray();
        foreach (var eid in u.EquipIds)
            equip.Add(new JsonObject
            {
                ["id"] = eid,
                ["is_slot"] = 0,
                ["enhancement_level"] = 0,
                ["enhancement_pt"] = 0,
            });

        return new JsonObject
        {
            ["id"] = u.UnitId,
            ["unit_rarity"] = u.Rarity,
            ["battle_rarity"] = 0,
            ["unit_level"] = level,
            ["promotion_level"] = u.PromotionLevel,
            ["connect_rank"] = 0,
            ["connect_rank_limit"] = 3,
            ["exceed_stage"] = 0,
            ["unit_exp"] = 0,
            ["get_time"] = 1577836800L,
            ["union_burst"] = new JsonArray(Skill(u.UnionBurst)),
            ["main_skill"] = mainSkills,
            ["ex_skill"] = u.ExSkill1 > 0 ? new JsonArray(Skill(u.ExSkill1)) : new JsonArray(),
            ["free_skill"] = new JsonArray(),
            ["equip_slot"] = equip,
            ["unique_equip_slot"] = new JsonArray(),
            ["ex_equip_slot"] = new JsonArray(),
            ["cb_ex_equip_slot"] = new JsonArray(),
            ["skin_data"] = new JsonObject
            {
                ["icon_skin_id"] = 0,
                ["sd_skin_id"] = 0,
                ["still_skin_id"] = 0,
                ["motion_id"] = 0,
            },
            ["favorite_flag"] = 0,
        };
    }

    /// <summary>
    /// Entrada mínima de unidad cuando no hay datos en master.db (p.ej. personajes nuevos
    /// que el cliente sí conoce). Skills por convención PCR, equipo vacío.
    /// </summary>
    public static JsonObject BuildMinimalUnitEntry(int unitId, int rarity = 3)
    {
        long b = unitId / 10;                 // 136201 -> 13620
        int level = 1;
        JsonObject Skill(long id) => new()
        {
            ["skill_id"] = id, ["skill_level"] = level, ["is_revolution_skill"] = false,
        };
        return new JsonObject
        {
            ["id"] = unitId,
            ["unit_rarity"] = Math.Clamp(rarity, 1, 3),
            ["battle_rarity"] = 0,
            ["unit_level"] = level,
            ["promotion_level"] = 1,
            ["connect_rank"] = 0,
            ["connect_rank_limit"] = 1,
            ["exceed_stage"] = 0,
            ["unit_exp"] = 0,
            ["get_time"] = 1577836800L,
            ["union_burst"] = new JsonArray(Skill(b * 100 + 1)),
            ["main_skill"] = new JsonArray(Skill(b * 100 + 2), Skill(b * 100 + 3)),
            ["ex_skill"] = new JsonArray(Skill(b * 100 + 501)),
            ["free_skill"] = new JsonArray(),
            ["equip_slot"] = new JsonArray(),
            ["unique_equip_slot"] = new JsonArray(),
            ["ex_equip_slot"] = new JsonArray(),
            ["cb_ex_equip_slot"] = new JsonArray(),
            ["skin_data"] = new JsonObject
            {
                ["icon_skin_id"] = 0, ["sd_skin_id"] = 0, ["still_skin_id"] = 0, ["motion_id"] = 0,
            },
            ["favorite_flag"] = 0,
        };
    }

    /// <summary>
    /// Mejora una unidad a estado fuerte con datos reales: nivel/exp máximos (experience_unit),
    /// rango máximo, equipo equipado y mejorado al máximo, skills al nivel.
    /// </summary>
    public static void EnhanceUnit(JsonObject u, int maxPromo, long[] equip6,
        int targetLevel, long targetExp, int maxEquipEnhance)
    {
        int curLevel = u["unit_level"]?.GetValue<int>() ?? 1;
        int level = Math.Max(curLevel, targetLevel);
        u["unit_level"] = level;
        if (targetExp > 0 && level <= targetLevel) u["unit_exp"] = targetExp;

        int curPromo = u["promotion_level"]?.GetValue<int>() ?? 1;
        if (maxPromo > 0) u["promotion_level"] = Math.Max(curPromo, maxPromo);

        if (equip6.Length == 6)
        {
            var eq = new JsonArray();
            foreach (var id in equip6)
                eq.Add(new JsonObject
                {
                    ["id"] = id, ["is_slot"] = 1,
                    ["enhancement_level"] = maxEquipEnhance, ["enhancement_pt"] = 0,
                });
            u["equip_slot"] = eq;
        }
        else if (u["equip_slot"]?.AsArray() is { } eqs)
            foreach (var s in eqs) if (s?.AsObject() is { } so)
            { so["is_slot"] = 1; so["enhancement_level"] = maxEquipEnhance; }

        foreach (var key in new[] { "union_burst", "main_skill", "ex_skill" })
            if (u[key]?.AsArray() is { } sk)
                foreach (var s in sk) if (s?.AsObject() is { } so) so["skill_level"] = level;
    }

    /// <summary>
    /// Genera reward_info_list con tasas reales de PCR (≈2.5% 3★, 18% 2★, 79.5% 1★).
    /// Elige una unidad POSEÍDA de la rareza sorteada y la entrega como duplicado (pieces).
    /// </summary>
    public static JsonArray BuildGachaRewardsByRate(IReadOnlyList<(int UnitId, int Rarity)> pool, int count)
    {
        var arr = new JsonArray();
        if (pool.Count == 0) return arr;
        var byRarity = pool.GroupBy(p => p.Rarity).ToDictionary(g => g.Key, g => g.ToList());
        int[] rarities = byRarity.Keys.OrderBy(x => x).ToArray();

        int RollRarity()
        {
            double roll = Rng.NextDouble() * 100.0;
            if (roll < 2.5) return PickAvailable(byRarity, rarities, 3);   // 3★
            if (roll < 20.5) return PickAvailable(byRarity, rarities, 2);  // 2★ (18%)
            return PickAvailable(byRarity, rarities, 1);                   // 1★
        }

        for (int i = 0; i < count; i++)
        {
            int rar = RollRarity();
            var list = byRarity[rar];
            var (unitId, rarity) = list[Rng.Next(list.Count)];
            arr.Add(new JsonObject
            {
                ["id"] = 90005,
                ["type"] = 2,
                ["count"] = 1,
                ["stock"] = 100 + Rng.Next(2000),
                ["exchange_data"] = new JsonObject
                {
                    ["unit_id"] = unitId.ToString(),
                    ["rarity"] = rarity.ToString(),
                    ["count"] = "1",
                },
                ["received"] = 1,
            });
        }
        return arr;
    }

    /// <summary>Devuelve la rareza deseada si hay unidades poseídas; si no, la más cercana disponible.</summary>
    private static int PickAvailable(Dictionary<int, List<(int, int)>> byRarity, int[] rarities, int want)
    {
        if (byRarity.ContainsKey(want)) return want;
        int best = rarities[0];
        foreach (var r in rarities) if (Math.Abs(r - want) < Math.Abs(best - want)) best = r;
        return best;
    }

    /// <summary>Genera reward_info_list con <paramref name="count"/> tiradas de unidades aleatorias.</summary>
    public static JsonArray BuildGachaRewards(IReadOnlyList<(int UnitId, int Rarity)> pool, int count)
    {
        var arr = new JsonArray();
        if (pool.Count == 0) return arr;
        for (int i = 0; i < count; i++)
        {
            var (unitId, rarity) = pool[Rng.Next(pool.Count)];
            arr.Add(new JsonObject
            {
                ["id"] = 90005,
                ["type"] = 2,
                ["count"] = 1,
                ["stock"] = 100 + Rng.Next(2000),
                ["exchange_data"] = new JsonObject
                {
                    ["unit_id"] = unitId.ToString(),
                    ["rarity"] = Math.Clamp(rarity, 1, 3).ToString(),
                    ["count"] = "1",
                },
                ["received"] = 1,
            });
        }
        return arr;
    }
}
