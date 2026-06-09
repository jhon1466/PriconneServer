using System.Text.Json.Nodes;
using PriconneServer.Data;

namespace PriconneServer;

/// <summary>
/// Compras de tienda: mapea slot -> item desde el listado (shop/item_list), añade el item
/// al inventario del estado y descuenta la moneda. Persistente.
/// </summary>
internal static class ShopActions
{
    public static bool Handles(string path) =>
        path is "shop/buy" or "shop/buy_bulk" or "shop/buy_multiple";

    public static async Task<string> HandleAsync(
        string path, long viewerId, JsonObject req, string seedDir, StateStore state, ILogger log)
    {
        int systemId = GetInt(req, "system_id");
        var lineup = LoadLineup(seedDir, systemId);     // slot_id -> (type, item_id, num, curId, curNum)

        // recopilar (slot, count) a comprar según el tipo de petición
        var buys = new List<(int slot, int count)>();
        if (req["buy_item_list"]?.AsArray() is { } bil)
            foreach (var b in bil)
                buys.Add((GetInt(b!.AsObject(), "slot_id"), Math.Max(1, GetInt(b.AsObject(), "count"))));
        else if (req["slot_ids"]?.AsArray() is { } sids)
            foreach (var s in sids) buys.Add((s!.GetValue<int>(), 1));
        else
            buys.Add((GetInt(req, "slot_id"), Math.Max(1, GetInt(req, "number"))));

        var purchase = new JsonArray();
        var itemData = new JsonArray();

        await state.MutateAsync(viewerId, doc =>
        {
            var items = doc["item_list"]?.AsArray();
            if (items is null) return;

            // registrar slots vendidos para que la tienda los recuerde (persistente)
            var sold = doc["_sold_slots"]?.AsObject() ?? new JsonObject();
            string skey = systemId.ToString();
            var soldArr = sold[skey]?.AsArray() ?? new JsonArray();

            foreach (var (slot, count) in buys)
            {
                soldArr.Add(slot);
            }
            sold[skey] = soldArr;
            doc["_sold_slots"] = sold;

            foreach (var (slot, count) in buys)
            {
                if (!lineup.TryGetValue(slot, out var info)) continue;
                long addNum = (long)info.num * count;

                // Solo items normales (type 2) van a item_list. Equipo/ex-equip/unidades
                // tienen otras listas y meterlos aquí cuelga el home; se omiten por seguridad.
                if (info.type != 2)
                {
                    purchase.Add(new JsonObject
                    {
                        ["id"] = info.itemId, ["type"] = info.type,
                        ["count"] = addNum, ["stock"] = 1, ["received"] = addNum,
                    });
                    continue;
                }

                // añadir item comprado
                long newStock = AddItem(items, info.itemId, info.type, addNum);
                purchase.Add(new JsonObject
                {
                    ["id"] = info.itemId, ["type"] = info.type,
                    ["count"] = addNum, ["stock"] = newStock, ["received"] = addNum,
                });

                // descontar moneda
                if (info.curId > 0)
                {
                    long left = AddItem(items, info.curId, 2, -(long)info.curNum * count);
                    itemData.Add(new JsonObject
                    { ["id"] = info.curId, ["type"] = 2, ["count"] = 0, ["stock"] = left });
                }
            }
        });
        log.LogInformation("shop {Path} system {S}: {N} compras", path, systemId, buys.Count);

        return Envelope(viewerId, new JsonObject
        {
            ["purchase_list"] = purchase,
            ["item_data"] = itemData,
        });
    }

    /// <summary>Añade (o resta) stock de un item; devuelve el nuevo stock.</summary>
    private static long AddItem(JsonArray items, int id, int type, long delta)
    {
        foreach (var it in items)
            if (it?.AsObject() is { } o && GetInt(o, "id") == id && GetInt(o, "type") == type)
            {
                long s = Math.Max(0, GetLong(o, "stock") + delta);
                o["stock"] = s;
                return s;
            }
        long ns = Math.Max(0, delta);
        items.Add(new JsonObject { ["type"] = type, ["id"] = id, ["stock"] = ns });
        return ns;
    }

    private static readonly Dictionary<(string, int), Dictionary<int, (int type, int itemId, int num, int curId, int curNum)>> Cache = new();

    private static Dictionary<int, (int type, int itemId, int num, int curId, int curNum)> LoadLineup(string seedDir, int systemId)
    {
        var key = (seedDir, systemId);
        if (Cache.TryGetValue(key, out var c)) return c;
        var map = new Dictionary<int, (int, int, int, int, int)>();
        var seed = JsonHelpers.LoadSeed(seedDir, "shop/item_list");
        if (seed?["data"]?["shop_list"]?.AsArray() is { } shops)
            foreach (var shop in shops)
            {
                if (shop?.AsObject() is not { } so || GetInt(so, "system_id") != systemId) continue;
                if (so["item_list"]?.AsArray() is { } il)
                    foreach (var item in il)
                        if (item?.AsObject() is { } io)
                        {
                            int slot = GetInt(io, "slot_id");
                            var price = io["price"]?.AsObject();
                            map[slot] = (GetInt(io, "type"), GetInt(io, "item_id"), Math.Max(1, GetInt(io, "num")),
                                price is null ? 0 : GetInt(price, "currency_id"),
                                price is null ? 0 : GetInt(price, "currency_num"));
                        }
            }
        Cache[key] = map;
        return map;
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
