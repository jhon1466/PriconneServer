using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;

namespace PriconneServer.Data;

/// <summary>
/// Almacén del estado mutable de la cuenta (el "data" de load/index) como documento JSON.
/// Se siembra una vez desde la semilla; las acciones del juego lo parchean y persiste.
/// </summary>
public sealed class StateStore(IDbContextFactory<UserDb> dbFactory, IConfiguration config, ILogger<StateStore> log)
{
    private readonly IDbContextFactory<UserDb> _dbFactory = dbFactory;
    private readonly string _seedDir = Path.Combine(AppContext.BaseDirectory, "seed");

    /// <summary>Documento de estado (data de load/index) para el jugador, sembrándolo si falta.</summary>
    public async Task<JsonObject> GetAsync(long viewerId)
    {
        await using var db = await _dbFactory.CreateDbContextAsync();
        var st = await db.States.FindAsync(viewerId);
        if (st is not null)
            return JsonNode.Parse(st.DataJson)!.AsObject();

        // sembrar desde la semilla load/index
        var seed = JsonHelpers.LoadSeed(_seedDir, "load/index");
        var data = seed?["data"]?.AsObject() ?? new JsonObject();
        string json = data.ToJsonString();
        db.States.Add(new AccountState { ViewerId = viewerId, DataJson = json });
        await db.SaveChangesAsync();
        log.LogInformation("Estado sembrado para viewer {Vid}", viewerId);
        return JsonNode.Parse(json)!.AsObject(); // desacoplado del árbol de la semilla
    }

    public async Task SaveAsync(long viewerId, JsonObject data)
    {
        await using var db = await _dbFactory.CreateDbContextAsync();
        var st = await db.States.FindAsync(viewerId);
        if (st is null)
        {
            db.States.Add(new AccountState { ViewerId = viewerId, DataJson = data.ToJsonString() });
        }
        else
        {
            st.DataJson = data.ToJsonString();
            db.States.Update(st);
        }
        await db.SaveChangesAsync();
    }

    /// <summary>Carga el estado, le aplica una mutación y lo guarda.</summary>
    public async Task MutateAsync(long viewerId, Action<JsonObject> mutate)
    {
        var data = await GetAsync(viewerId);
        mutate(data);
        await SaveAsync(viewerId, data);
    }
}
