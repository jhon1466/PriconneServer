using System.Text.Json.Nodes;
using PriconneServer.Data;

namespace PriconneServer;

/// <summary>Guardar formaciones de batalla (deck_list / user_my_party) en el estado. Persistente.</summary>
internal static class DeckActions
{
    public static bool Handles(string path) =>
        path is "deck/update" or "deck/update_list" or "my_party/set_party" or "practice/update_deck";

    public static async Task<string> HandleAsync(
        string path, long viewerId, JsonObject req, StateStore state, ILogger log)
    {
        await state.MutateAsync(viewerId, doc =>
        {
            switch (path)
            {
                case "deck/update":
                    UpdateDeck(doc, req);
                    break;
                case "deck/update_list":
                    if (req["deck_list"]?.AsArray() is { } dl)
                        foreach (var d in dl) if (d?.AsObject() is { } do2) UpdateDeck(doc, do2);
                    break;
                case "my_party/set_party":
                    UpdateMyParty(doc, req);
                    break;
            }
        });
        log.LogInformation("deck {Path} guardado", path);
        return Envelope(viewerId, new JsonObject());
    }

    /// <summary>Actualiza una entrada de deck_list por deck_number con los unit_id_1..5.</summary>
    private static void UpdateDeck(JsonObject doc, JsonObject req)
    {
        int num = GetInt(req, "deck_number");
        if (num <= 0) return;
        var list = doc["deck_list"]?.AsArray();
        if (list is null) { list = new JsonArray(); doc["deck_list"] = list; }

        JsonObject? target = null;
        foreach (var d in list)
            if (d?.AsObject() is { } o && GetInt(o, "deck_number") == num) { target = o; break; }
        if (target is null)
        {
            target = new JsonObject { ["deck_number"] = num };
            list.Add(target);
        }
        for (int i = 1; i <= 5; i++)
            if (req[$"unit_id_{i}"] is { } u) target[$"unit_id_{i}"] = u.GetValue<int>();
    }

    /// <summary>Actualiza user_my_party por tab/party_number.</summary>
    private static void UpdateMyParty(JsonObject doc, JsonObject req)
    {
        int tab = GetInt(req, "tab_number");
        int party = GetInt(req, "party_number");
        var list = doc["user_my_party"]?.AsArray();
        if (list is null) { list = new JsonArray(); doc["user_my_party"] = list; }

        JsonObject? target = null;
        foreach (var p in list)
            if (p?.AsObject() is { } o && GetInt(o, "tab_number") == tab && GetInt(o, "party_number") == party)
            { target = o; break; }
        if (target is null)
        {
            target = new JsonObject { ["tab_number"] = tab, ["party_number"] = party };
            list.Add(target);
        }
        for (int i = 1; i <= 5; i++)
            if (req[$"unit_id_{i}"] is { } u) target[$"unit_id_{i}"] = u.GetValue<int>();
        if (req["party_name"] is { } pn) target["party_name"] = pn.GetValue<string>();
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
