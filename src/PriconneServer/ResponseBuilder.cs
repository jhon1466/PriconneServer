using System.Text.Json.Nodes;
using PriconneServer.Data;

namespace PriconneServer;

/// <summary>
/// Construye la respuesta JSON: parte de la semilla y sobreescribe los campos del
/// jugador desde users.db, refrescando data_headers.
/// </summary>
internal static class ResponseBuilder
{
    public static async Task<string> BuildAsync(
        string path, long viewerId, string reqJson, string seedDir,
        AccountService accounts, MasterService master, StateStore state, ILogger log)
    {
        // --- ECONOMÍA: aplica costes/recompensas de recursos antes de procesar la acción ---
        if (viewerId > 0)
            await ApplyEconomy(path, reqJson, viewerId, accounts, master, state, log);

        // --- Acciones de escritura (mutaciones que persisten en la DB) ---
        if (path == "profile/rename")
            return await HandleRename(viewerId, reqJson, accounts);
        if (path == "profile/favorite_unit")
            return await HandleFavoriteUnit(viewerId, reqJson, accounts);
        if (path == "profile/update_comment")
            return await HandleUpdateComment(viewerId, reqJson, accounts);
        if (CaravanActions.Handles(path))
            return await CaravanActions.HandleAsync(path, viewerId,
                System.Text.Json.Nodes.JsonNode.Parse(reqJson)?.AsObject() ?? new(), seedDir, accounts, state, log);
        if (EnhanceActions.Handles(path))
            return await EnhanceActions.HandleAsync(path, viewerId,
                System.Text.Json.Nodes.JsonNode.Parse(reqJson)?.AsObject() ?? new(), seedDir, master, state, log);
        if (DeckActions.Handles(path))
            return await DeckActions.HandleAsync(path, viewerId,
                System.Text.Json.Nodes.JsonNode.Parse(reqJson)?.AsObject() ?? new(), state, log);
        if (PresentActions.Handles(path))
            return await PresentActions.HandleAsync(path, viewerId,
                System.Text.Json.Nodes.JsonNode.Parse(reqJson)?.AsObject() ?? new(), seedDir, accounts, state, log);
        if (ShopActions.Handles(path))
            return await ShopActions.HandleAsync(path, viewerId,
                System.Text.Json.Nodes.JsonNode.Parse(reqJson)?.AsObject() ?? new(), seedDir, state, log);
        if (GameActions.Handles(path))
            return await GameActions.HandleAsync(path, viewerId, reqJson, seedDir, state, master, log);

        var root = JsonHelpers.LoadSeed(seedDir, path);
        if (root is null)
        {
            log.LogWarning("Sin semilla para /{Path}", path);
            return EmptyEnvelope(viewerId);
        }

        var acc = viewerId > 0 ? await accounts.FindAsync(viewerId) : null;

        switch (path)
        {
            case "load/index" when acc is not null:
                // Servir el estado mutable desde la DB (persistente), no la semilla fija.
                root["data"] = await state.GetAsync(viewerId);
                OverlayLoadIndex(root, acc, master);              // usa campos internos
                foreach (var k in new[] { "_sold_slots", "_received_presents", "_claimed_missions", "_quest_clears", "_gacha_points", "_reset_day", "_daily_claimed", "_caravan" })
                    root["data"]?.AsObject().Remove(k);            // limpiar internos al final
                break;
            case "shop/item_list":
            case "shop/connect_shop_item_list":
                await OverlayShopSold(root, viewerId, state);
                break;
            case "present/index":
                await OverlayPresents(root, viewerId, state);
                break;
            case "home/index":
                await OverlayHomeQuests(root, viewerId, state);
                break;
            case "caravan/top":
                await CaravanActions.OverlayTop(root, viewerId, state);
                break;
            case "daily_task/save_rewards":
                await RewardApplier.Apply(
                    System.Text.Json.Nodes.JsonNode.Parse(reqJson)?["reward_info"]?.AsArray(),
                    viewerId, accounts, state, log);
                break;
            case "mission/accept":
                await RewardApplier.Apply(root["data"]?["rewards"]?.AsArray(), viewerId, accounts, state, log);
                await MarkMissionsClaimed(viewerId, seedDir, state);
                break;
            case "mission/index":
                await EnsureDailyReset(viewerId, state, log);
                await OverlayMissions(root, viewerId, state);
                break;
            case "check/game_start" when acc is not null: OverlayGameStart(root, acc); break;
            case "profile/get_profile" when acc is not null:
            case "profile_maker/get_my_profile" when acc is not null:
                OverlayProfileName(root, acc); break;
            case "gacha/exec": await OverlayGachaExec(root, reqJson, master, state, viewerId); break;
            case "shop/recover_stamina" when acc is not null:
                if (root["data"]?.AsObject() is { } rs)
                {
                    if (rs["user_jewel"]?.AsObject() is { } j)
                    { j["free_jewel"] = acc.FreeJewel; j["paid_jewel"] = acc.PaidJewel; }
                    if (rs["user_info"]?.AsObject() is { } ui2)
                    { ui2["user_stamina"] = acc.Stamina; ui2["max_stamina"] = acc.MaxStamina; }
                }
                break;
        }

        // Endpoints que ENTREGAN recompensas en su respuesta -> aplicarlas al estado.
        if (acc is not null && RewardClaimEndpoints.TryGetValue(path, out var field))
            await RewardApplier.Apply(root["data"]?[field]?.AsArray(), viewerId, accounts, state, log);

        // dungeon/skip: recompensas anidadas en skip_result_list[].reward_list -> aplanar.
        if (acc is not null && path == "dungeon/skip"
            && root["data"]?["skip_result_list"]?.AsArray() is { } skips)
        {
            var flat = new JsonArray();
            foreach (var s in skips)
                if (s?["reward_list"]?.AsArray() is { } rl)
                    foreach (var r in rl) if (r is not null) flat.Add(r.DeepClone());
            await RewardApplier.Apply(flat, viewerId, accounts, state, log);
        }

        RefreshHeaders(root, viewerId);
        return root.ToJsonString();
    }

    // Acciones que entregan recompensas en la respuesta (campo -> aplicar). Arena, clan, dungeon, eventos...
    private static readonly Dictionary<string, string> RewardClaimEndpoints = new()
    {
        ["arena/time_reward_accept"] = "reward_info",
        ["grand_arena/time_reward_accept"] = "reward_info",
        ["mirage/receive_reward"] = "reward_info",
        ["battlepass/receive_level_reward"] = "reward_list",
        ["battlepass/receive_mission_reward"] = "reward_list",
        ["event/shiori__quest_finish"] = "reward_list",
        ["training_quest/quest_skip"] = "bonus_reward_list",
        ["quest/quest_skip_multiple"] = "bonus_reward_list",
        ["seven/quest_finish"] = "reward_list",
        ["clan/like"] = "reward_list",
        ["mirage/nemesis_skip_multiple"] = "drop_reward_list",
        ["byway_quest/battle_finish"] = "reward_list",
        ["mirage/floor_quest_finish"] = "drop_reward_list",
    };

    // Acciones que gastan ORO (mejoras de personaje/equipo). Coste fijo razonable.
    private static readonly Dictionary<string, long> GoldCosts = new()
    {
        ["unit/multi_evolution"] = 50000,
        ["unit/automatic_enhance"] = 30000,
        ["unit/multi_automatic_enhance"] = 30000,
        ["unit/free_automatic_enhance"] = 0,
        ["unit/multi_equip"] = 20000,
        ["unit/equip_ex"] = 10000,
        ["equipment/enhance"] = 20000,
        ["equipment/enhance_ex"] = 20000,
        ["equipment/multi_enhance_unique"] = 50000,
        ["equipment/rankup_ex"] = 40000,
        ["connect_rank/enhance"] = 30000,
        ["princess_knight/enhance_talent_level"] = 30000,
        ["princess_knight/enhance_talent_skill"] = 30000,
    };

    /// <summary>Aplica costes/recompensas de recursos (oro, jewels, stamina) y persiste.</summary>
    private static async Task ApplyEconomy(
        string path, string reqJson, long viewerId, AccountService accounts, MasterService master,
        StateStore state, ILogger log)
    {
        if (path == "quest/start")
        {
            int qid = (int)(JsonHelpers.ExtractLong(reqJson, "quest_id") ?? 0);
            int cost = master.GetQuestStamina(qid);
            if (cost <= 0) cost = 10;
            await accounts.UpdateAsync(viewerId, a => a.Stamina = Math.Max(0, a.Stamina - cost));
            log.LogInformation("eco quest/start -stamina {C}", cost);
        }
        else if (path == "quest/finish")
        {
            // Recompensas REALES del quest desde master.db + team_exp + oro de drop.
            int qid = (int)(JsonHelpers.ExtractLong(reqJson, "quest_id") ?? 0);
            var (rewards, teamExp) = master.GetQuestRewards(qid);
            var arr = new JsonArray();
            foreach (var (type, id, num) in rewards)
                arr.Add(new JsonObject { ["type"] = type, ["id"] = id, ["count"] = num });
            await RewardApplier.Apply(arr, viewerId, accounts, state, log);
            long gold = master.GetQuestGold(qid);                            // oro REAL de las oleadas
            if (gold <= 0) gold = Math.Max(1000, master.GetQuestStamina(qid) * 100);
            await accounts.UpdateAsync(viewerId, a => { a.Gold += gold; a.TeamExp += teamExp; });

            // registrar la quest como completada (3★) y su contador
            await state.MutateAsync(viewerId, doc =>
            {
                var clears = doc["_quest_clears"]?.AsObject() ?? new JsonObject();
                string k = qid.ToString();
                int cnt = clears[k]?["count"]?.GetValue<int>() ?? 0;
                clears[k] = new JsonObject { ["clear_flg"] = 3, ["count"] = cnt + 1 };
                doc["_quest_clears"] = clears;
            });
            log.LogInformation("eco quest/finish: {N} drops, +{G} oro, +{E} exp, quest {Q} 3★", rewards.Count, gold, teamExp, qid);
        }
        else if (path == "gacha/exec")
        {
            int times = (int)(JsonHelpers.ExtractLong(reqJson, "gacha_times") ?? 1);
            if (times < 1) times = 1;
            long cost = times * 150L;
            await accounts.UpdateAsync(viewerId, a =>
            {
                long fromFree = Math.Min(a.FreeJewel, cost);
                a.FreeJewel -= fromFree;
                a.PaidJewel = Math.Max(0, a.PaidJewel - (cost - fromFree));
            });
            log.LogInformation("eco gacha x{T} -{C} jewels", times, cost);
        }
        else if (path == "shop/recover_stamina")
        {
            // Recargar stamina con jewels: rellena al máximo, descuenta 50 jewels.
            await accounts.UpdateAsync(viewerId, a =>
            {
                a.Stamina = a.MaxStamina;
                long c = 50;
                long fromFree = Math.Min(a.FreeJewel, c);
                a.FreeJewel -= fromFree;
                a.PaidJewel = Math.Max(0, a.PaidJewel - (c - fromFree));
            });
            log.LogInformation("eco recover_stamina: stamina=max, -50 jewels");
        }
        else if (path == "gacha/exchange_point")
        {
            // Canje de Pt (spark): descuenta los puntos del exchange_id. El personaje solo
            // se entrega si ya se posee (los nuevos chocan con el muro del cliente).
            int exId = (int)(JsonHelpers.ExtractLong(reqJson, "exchange_id") ?? 0);
            int spent = (int)(JsonHelpers.ExtractLong(reqJson, "current_point") ?? 200);
            if (exId > 0)
                await state.MutateAsync(viewerId, doc =>
                {
                    var gp = doc["_gacha_points"]?.AsObject() ?? new JsonObject();
                    int cur = gp[exId.ToString()]?.GetValue<int>() ?? spent;
                    gp[exId.ToString()] = Math.Max(0, cur - 200);
                    doc["_gacha_points"] = gp;
                });
            log.LogInformation("eco gacha/exchange_point exId {E} -200 Pt", exId);
        }
        else if (GoldCosts.TryGetValue(path, out var gcost) && gcost > 0)
        {
            await accounts.UpdateAsync(viewerId, a => a.Gold = Math.Max(0, a.Gold - gcost));
            log.LogInformation("eco {P} -{C} oro", path, gcost);
        }
    }

    /// <summary>profile/rename: cambia el nombre del jugador y lo persiste.</summary>
    private static async Task<string> HandleRename(long viewerId, string reqJson, AccountService accounts)
    {
        string? newName = null;
        try { newName = System.Text.Json.Nodes.JsonNode.Parse(reqJson)?["user_name"]?.GetValue<string>(); }
        catch { }

        if (!string.IsNullOrEmpty(newName) && viewerId > 0)
            await accounts.UpdateAsync(viewerId, a => a.Name = newName);

        var o = new JsonObject
        {
            ["data_headers"] = new JsonObject
            {
                ["result_code"] = 1,
                ["sid"] = "",
                ["servertime"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                ["viewer_id"] = viewerId,
            },
            ["data"] = new JsonObject { ["user_name"] = newName ?? "" },
        };
        return o.ToJsonString();
    }

    /// <summary>profile/favorite_unit: cambia la unidad favorita y la persiste.</summary>
    private static async Task<string> HandleFavoriteUnit(long viewerId, string reqJson, AccountService accounts)
    {
        int unitId = 0;
        try { unitId = System.Text.Json.Nodes.JsonNode.Parse(reqJson)?["unit_id"]?.GetValue<int>() ?? 0; }
        catch { }
        if (unitId > 0 && viewerId > 0)
            await accounts.UpdateAsync(viewerId, a => a.FavoriteUnitId = unitId);
        return SuccessEnvelope(viewerId, new JsonObject { ["unit_id"] = unitId });
    }

    /// <summary>profile/update_comment: cambia el comentario del perfil y lo persiste.</summary>
    private static async Task<string> HandleUpdateComment(long viewerId, string reqJson, AccountService accounts)
    {
        string? c = null;
        try { c = System.Text.Json.Nodes.JsonNode.Parse(reqJson)?["user_comment"]?.GetValue<string>(); }
        catch { }
        if (c is not null && viewerId > 0)
            await accounts.UpdateAsync(viewerId, a => a.Comment = c);
        return SuccessEnvelope(viewerId, new JsonObject { ["user_comment"] = c ?? "" });
    }

    private static string SuccessEnvelope(long viewerId, JsonObject data) => new JsonObject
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

    /// <summary>
    /// Genera reward_info_list como DUPLICADOS (fragmentos) de unidades que el jugador YA
    /// tiene, para que el cliente nunca dispare la presentación de "personaje nuevo" (crash).
    /// </summary>
    private static async Task OverlayGachaExec(
        JsonObject root, string reqJson, MasterService master, StateStore state, long viewerId)
    {
        var data = root["data"]?.AsObject();
        if (data is null) return;

        int times = 1;
        try
        {
            var v = System.Text.Json.Nodes.JsonNode.Parse(reqJson)?["gacha_times"];
            if (v is not null) times = v.GetValue<int>();
        }
        catch { }
        if (times < 1) times = 1;

        // SOLO unidades que el jugador YA posee (según el estado actual) -> siempre duplicado.
        var owned = new HashSet<int>();
        var doc = await state.GetAsync(viewerId);
        if (doc["unit_list"]?.AsArray() is { } ul)
            foreach (var u in ul)
                if (u?["id"]?.GetValue<int>() is { } id) owned.Add(id);

        var rarityById = master.GetAllUnits().ToDictionary(x => x.UnitId, x => x.Rarity);
        var pool = owned
            .Select(id => (UnitId: id, Rarity: rarityById.TryGetValue(id, out var r) ? r : 3))
            .ToList();

        if (pool.Count > 0)
            data["reward_info_list"] = GameLogic.BuildGachaRewardsByRate(pool, times);

        // Sumar puntos de gacha (Pt de intercambio) por exchange_id y persistir.
        int gachaId = (int)(JsonHelpers.ExtractLong(reqJson, "gacha_id") ?? 0);
        int exchangeId = master.GetGachaExchangeId(gachaId);
        if (exchangeId == 0)
            exchangeId = data["gacha_point_info"]?["exchange_id"]?.GetValue<int>() ?? 0;
        if (exchangeId > 0)
        {
            int max = data["gacha_point_info"]?["max_point"]?.GetValue<int>() ?? 200;
            int newPoint = 0;
            await state.MutateAsync(viewerId, doc =>
            {
                var gp = doc["_gacha_points"]?.AsObject() ?? new JsonObject();
                string k = exchangeId.ToString();
                int cur = gp[k]?.GetValue<int>() ?? -1;
                if (cur < 0) cur = data["gacha_point_info"]?["current_point"]?.GetValue<int>() ?? 0; // semilla inicial
                newPoint = Math.Min(max, cur + times);
                gp[k] = newPoint;
                doc["_gacha_points"] = gp;
            });
            data["gacha_point_info"] = new JsonObject
            { ["exchange_id"] = exchangeId, ["current_point"] = newPoint, ["max_point"] = max };
        }
    }

    /// <summary>Registra como reclamadas las misiones que estaban reclamables (status 1) en la semilla.</summary>
    private static async Task MarkMissionsClaimed(long viewerId, string seedDir, StateStore state)
    {
        var seedMissions = JsonHelpers.LoadSeed(seedDir, "mission/index")?["data"]?["missions"]?.AsArray();
        if (seedMissions is null) return;
        await state.MutateAsync(viewerId, doc =>
        {
            var claimed = doc["_claimed_missions"]?.AsObject() ?? new JsonObject();
            foreach (var m in seedMissions)
                if (m?["mission_status"]?.GetValue<int>() == 1
                    && m["mission_id"]?.GetValue<long>() is { } mid)
                    claimed[mid.ToString()] = 1;
            doc["_claimed_missions"] = claimed;
        });
    }

    /// <summary>Día de juego (reset diario a las 5:00 JST = UTC+4 desde medianoche).</summary>
    private static string GameDay() => DateTimeOffset.UtcNow.AddHours(4).ToString("yyyyMMdd");

    /// <summary>Si cambió el día de juego, limpia las misiones/diarias reclamadas (reset diario).</summary>
    private static async Task EnsureDailyReset(long viewerId, StateStore state, ILogger log)
    {
        var doc = await state.GetAsync(viewerId);
        string today = GameDay();
        if (doc["_reset_day"]?.GetValue<string>() == today) return;
        await state.MutateAsync(viewerId, d =>
        {
            d["_claimed_missions"] = new JsonObject();   // misiones diarias reclamables otra vez
            d.Remove("_daily_claimed");
            d["_reset_day"] = today;
        });
        log.LogInformation("daily reset aplicado ({Day})", today);
    }

    /// <summary>Marca como reclamadas (status 2) las misiones ya reclamadas en mission/index.</summary>
    private static async Task OverlayMissions(JsonObject root, long viewerId, StateStore state)
    {
        var doc = await state.GetAsync(viewerId);
        if (doc["_claimed_missions"]?.AsObject() is not { } claimed) return;
        if (root["data"]?["missions"]?.AsArray() is not { } missions) return;
        foreach (var m in missions)
            if (m?.AsObject() is { } mo
                && mo["mission_id"]?.GetValue<long>() is { } mid
                && claimed[mid.ToString()] is not null
                && mo["mission_status"]?.GetValue<int>() == 1)
                mo["mission_status"] = 2;     // reclamada
    }

    /// <summary>Refleja en home/index las quests completadas (clear_flg/total_clear_count) persistidas.</summary>
    private static async Task OverlayHomeQuests(JsonObject root, long viewerId, StateStore state)
    {
        var doc = await state.GetAsync(viewerId);
        if (doc["_quest_clears"]?.AsObject() is not { } clears) return;
        var ql = root["data"]?["quest_list"]?.AsArray();
        if (ql is null) { ql = new JsonArray(); if (root["data"]?.AsObject() is { } dd) dd["quest_list"] = ql; }

        var existing = new HashSet<long>();
        foreach (var q in ql) if (q?["quest_id"]?.GetValue<long>() is { } id) existing.Add(id);

        foreach (var kv in clears)
        {
            if (!long.TryParse(kv.Key, out var qid)) continue;
            int flg = kv.Value?["clear_flg"]?.GetValue<int>() ?? 3;
            int cnt = kv.Value?["count"]?.GetValue<int>() ?? 1;
            JsonObject? entry = null;
            foreach (var q in ql) if (q?["quest_id"]?.GetValue<long>() == qid) { entry = q.AsObject(); break; }
            if (entry is null)
                ql.Add(new JsonObject
                {
                    ["quest_id"] = qid, ["clear_flg"] = flg, ["result_type"] = 2,
                    ["daily_clear_count"] = 0, ["daily_recovery_count"] = 0, ["total_clear_count"] = cnt,
                });
            else
            {
                if ((entry["clear_flg"]?.GetValue<int>() ?? 0) < flg) entry["clear_flg"] = flg;
                entry["total_clear_count"] = (entry["total_clear_count"]?.GetValue<int>() ?? 0) + cnt;
            }
        }
    }

    /// <summary>Quita de present/index los regalos ya recibidos (no reaparecen).</summary>
    private static async Task OverlayPresents(JsonObject root, long viewerId, StateStore state)
    {
        var doc = await state.GetAsync(viewerId);
        var recv = new HashSet<long>();
        if (doc["_received_presents"]?.AsArray() is { } r)
            foreach (var x in r) if (x is not null) recv.Add(x.GetValue<long>());
        if (recv.Count == 0) return;

        if (root["data"]?["present_info_list"]?.AsArray() is { } list)
        {
            for (int i = list.Count - 1; i >= 0; i--)
                if (list[i]?["present_id"]?.GetValue<long>() is { } pid && recv.Contains(pid))
                    list.RemoveAt(i);
            root["data"]!["present_count"] = list.Count;
        }
    }

    /// <summary>Marca como agotados (sold=1) los slots ya comprados, según el estado guardado.</summary>
    private static async Task OverlayShopSold(JsonObject root, long viewerId, StateStore state)
    {
        var doc = await state.GetAsync(viewerId);
        if (doc["_sold_slots"]?.AsObject() is not { } sold) return;
        if (root["data"]?["shop_list"]?.AsArray() is not { } shops) return;

        foreach (var shop in shops)
        {
            if (shop?.AsObject() is not { } so) continue;
            string skey = (so["system_id"]?.GetValue<int>() ?? 0).ToString();
            if (sold[skey]?.AsArray() is not { } slots) continue;
            var soldSet = new HashSet<int>();
            foreach (var s in slots) if (s is not null) soldSet.Add(s.GetValue<int>());
            if (so["item_list"]?.AsArray() is { } il)
                foreach (var item in il)
                    if (item?.AsObject() is { } io && io["slot_id"]?.GetValue<int>() is { } sid && soldSet.Contains(sid))
                        io["sold"] = 1;
        }
    }

    private static void OverlayLoadIndex(JsonObject root, Account acc, MasterService master)
    {
        var data = root["data"]?.AsObject();
        if (data is null) return;

        // Desbloquear todos los personajes: añadir al unit_list los que falten,
        // usando datos reales de master.db (skills y equipo por rango).
        if (Environment.GetEnvironmentVariable("UNLOCK_ALL") == "1"
            && data["unit_list"]?.AsArray() is { } unitList)
        {
            var owned = new HashSet<int>();
            foreach (var u in unitList)
                if (u?["id"]?.GetValue<int>() is { } id) owned.Add(id);

            var charaInfo = data["user_chara_info"]?.AsArray();

            int limit = int.TryParse(Environment.GetEnvironmentVariable("UNLOCK_LIMIT"), out var l) ? l : int.MaxValue;
            int added = 0;
            foreach (var ub in master.GetUnitBuilds())
            {
                if (added >= limit) break;
                if (owned.Add(ub.UnitId))
                {
                    unitList.Add(GameLogic.BuildUnitEntry(ub));
                    // cada unidad necesita su entrada de afecto correlacionada
                    charaInfo?.Add(new System.Text.Json.Nodes.JsonObject
                    {
                        ["chara_id"] = ub.UnitId / 100,
                        ["chara_love"] = 0,
                        ["love_level"] = 1,
                    });
                    added++;
                }
            }
        }

        if (data["user_info"]?.AsObject() is { } ui)
        {
            ui["user_name"] = acc.Name;
            ui["user_comment"] = acc.Comment;
            ui["team_level"] = acc.TeamLevel;
            ui["team_exp"] = acc.TeamExp;
            ui["user_stamina"] = acc.Stamina;
            ui["max_stamina"] = acc.MaxStamina;
            // El cliente calcula la stamina mostrada con este timestamp (regen ~6min/punto).
            // Debe ser "ahora + (max - actual)*360s" para que muestre la stamina real.
            long deficit = Math.Max(0, acc.MaxStamina - acc.Stamina);
            ui["stamina_full_recovery_time"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + deficit * 360L;
            if (acc.FavoriteUnitId > 0) ui["favorite_unit_id"] = acc.FavoriteUnitId;
        }
        // Puntos de gacha persistidos -> reflejar en gacha_point_info_list por exchange_id.
        if (data["_gacha_points"]?.AsObject() is { } gp
            && data["gacha_point_info_list"]?.AsArray() is { } gpl)
            foreach (var e in gpl)
                if (e?.AsObject() is { } eo
                    && eo["exchange_id"]?.GetValue<int>() is { } exId
                    && gp[exId.ToString()]?.GetValue<int>() is { } pts)
                    eo["current_point"] = pts;

        if (data["user_gold"]?.AsObject() is { } gold)
            gold["gold_id_free"] = acc.Gold;
        if (data["user_jewel"]?.AsObject() is { } jewel)
        {
            jewel["free_jewel"] = acc.FreeJewel;
            jewel["paid_jewel"] = acc.PaidJewel;
        }
    }

    /// <summary>Sobreescribe el nombre/comentario en el perfil propio (si el viewer_id coincide).</summary>
    private static void OverlayProfileName(JsonObject root, Account acc)
    {
        if (root["data"]?["user_info"]?.AsObject() is { } ui)
        {
            long vid = ui["viewer_id"]?.GetValue<long>() ?? 0;
            if (vid == 0 || vid == acc.ViewerId)
            {
                ui["user_name"] = acc.Name;
                if (ui["user_comment"] is not null) ui["user_comment"] = acc.Comment;
            }
        }
    }

    private static void OverlayGameStart(JsonObject root, Account acc)
    {
        if (root["data"]?.AsObject() is { } data)
        {
            data["now_name"] = acc.Name;
            data["now_team_level"] = acc.TeamLevel;

            // Experimento: forzar verificación/descarga de recursos para que el cliente
            // baje del CDN los assets de personajes nuevos (al desbloquear todos).
            if (Environment.GetEnvironmentVariable("FORCE_RESOURCE_DOWNLOAD") == "1")
            {
                data["resource_fix"] = false;
                if (data["bundle_fix"] is not null) data["bundle_fix"] = false;
            }
        }
    }

    private static void RefreshHeaders(JsonObject root, long viewerId)
    {
        var h = root["data_headers"]?.AsObject() ?? new JsonObject();
        h["result_code"] = 1;
        h["servertime"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (h["sid"] is null) h["sid"] = "";
        if (viewerId > 0) h["viewer_id"] = viewerId;
        root["data_headers"] = h;
    }

    private static string EmptyEnvelope(long viewerId)
    {
        var o = new JsonObject
        {
            ["data_headers"] = new JsonObject
            {
                ["result_code"] = 1,
                ["sid"] = "",
                ["servertime"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                ["viewer_id"] = viewerId,
            },
            ["data"] = new JsonObject(),
        };
        return o.ToJsonString();
    }
}
