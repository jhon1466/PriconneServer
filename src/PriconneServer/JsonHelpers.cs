using System.Text.Json;
using System.Text.Json.Nodes;

namespace PriconneServer;

internal static class JsonHelpers
{
    public static long ExtractViewerId(string reqJson)
    {
        try
        {
            var v = JsonNode.Parse(reqJson)?["viewer_id"];
            if (v is null) return 0;
            return v.GetValueKind() == JsonValueKind.String
                ? long.TryParse(v.GetValue<string>(), out var n) ? n : 0
                : v.GetValue<long>();
        }
        catch { return 0; }
    }

    /// <summary>Extrae un campo numérico (long) de un JSON, o null.</summary>
    public static long? ExtractLong(string json, string key)
    {
        try
        {
            var v = JsonNode.Parse(json)?[key];
            if (v is null) return null;
            return v.GetValueKind() == JsonValueKind.String
                ? long.TryParse(v.GetValue<string>(), out var n) ? n : null
                : v.GetValue<long>();
        }
        catch { return null; }
    }

    /// <summary>Carga un archivo semilla como JsonObject, o null si no existe.</summary>
    public static JsonObject? LoadSeed(string seedDir, string path)
    {
        string file = Path.Combine(seedDir, path.Replace("/", "__") + ".json");
        if (!File.Exists(file)) return null;
        return JsonNode.Parse(File.ReadAllText(file))!.AsObject();
    }
}
