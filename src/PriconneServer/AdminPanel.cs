using PriconneServer.Data;

namespace PriconneServer;

/// <summary>Mini panel web para editar la cuenta sin tocar la DB a mano.</summary>
internal static class AdminPanel
{
    public static void Map(WebApplication app, AccountService accounts, StateStore state)
    {
        // Página HTML
        app.MapGet("/admin", () => Results.Content(Html, "text/html; charset=utf-8"));

        // Leer la cuenta (la primera)
        app.MapGet("/admin/account", async () =>
        {
            var a = await accounts.GetFirstAsync();
            if (a is null) return Results.NotFound(new { error = "no hay cuenta" });
            return Results.Json(new
            {
                a.ViewerId, a.Name, a.Comment, a.TeamLevel, a.TeamExp,
                a.Gold, a.FreeJewel, a.PaidJewel, a.Stamina, a.MaxStamina, a.FavoriteUnitId,
            });
        });

        // Guardar cambios
        app.MapPost("/admin/account", async (AccountEdit edit) =>
        {
            bool ok = await accounts.UpdateAsync(edit.ViewerId, a =>
            {
                if (edit.Name is not null) a.Name = edit.Name;
                if (edit.Comment is not null) a.Comment = edit.Comment;
                if (edit.TeamLevel is { } tl) a.TeamLevel = tl;
                if (edit.Gold is { } g) a.Gold = g;
                if (edit.FreeJewel is { } fj) a.FreeJewel = fj;
                if (edit.PaidJewel is { } pj) a.PaidJewel = pj;
                if (edit.Stamina is { } s) a.Stamina = s;
                if (edit.MaxStamina is { } ms) a.MaxStamina = ms;
                if (edit.FavoriteUnitId is { } fu) a.FavoriteUnitId = fu;
            });
            return ok ? Results.Ok(new { ok = true }) : Results.NotFound(new { error = "cuenta no encontrada" });
        });

        // Maximizar inventario: pone stock alto a todos los items del estado guardado.
        app.MapPost("/admin/items/max", async () =>
        {
            var a = await accounts.GetFirstAsync();
            if (a is null) return Results.NotFound(new { error = "no hay cuenta" });
            int count = 0;
            await state.MutateAsync(a.ViewerId, doc =>
            {
                if (doc["item_list"]?.AsArray() is { } items)
                    foreach (var it in items)
                        if (it?.AsObject() is { } o) { o["stock"] = 9999999; count++; }
            });
            return Results.Ok(new { ok = true, count });
        });
    }

    public sealed class AccountEdit
    {
        public long ViewerId { get; set; }
        public string? Name { get; set; }
        public string? Comment { get; set; }
        public int? TeamLevel { get; set; }
        public long? Gold { get; set; }
        public long? FreeJewel { get; set; }
        public long? PaidJewel { get; set; }
        public int? Stamina { get; set; }
        public int? MaxStamina { get; set; }
        public int? FavoriteUnitId { get; set; }
    }

    private const string Html = """
<!DOCTYPE html>
<html lang="es">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>PriconneServer · Cuenta</title>
<style>
  body{font-family:system-ui,sans-serif;background:#1e1e2e;color:#cdd6f4;max-width:480px;margin:2rem auto;padding:1rem}
  h1{font-size:1.3rem;color:#f5c2e7}
  label{display:block;margin:.6rem 0 .2rem;font-size:.85rem;color:#a6adc8}
  input{width:100%;padding:.5rem;border:1px solid #45475a;border-radius:6px;background:#313244;color:#cdd6f4;box-sizing:border-box}
  button{margin-top:1rem;width:100%;padding:.7rem;border:0;border-radius:6px;background:#89b4fa;color:#1e1e2e;font-weight:bold;font-size:1rem;cursor:pointer}
  button:hover{background:#b4befe}
  #msg{margin-top:1rem;padding:.6rem;border-radius:6px;text-align:center;display:none}
  .ok{background:#a6e3a1;color:#1e1e2e}.err{background:#f38ba8;color:#1e1e2e}
  .row{display:flex;gap:.6rem}.row>div{flex:1}
  small{color:#6c7086}
</style>
</head>
<body>
<h1>⚙️ Editar cuenta</h1>
<small>viewer_id: <span id="vid">—</span> · reinicia/recarga el juego para ver los cambios</small>
<label>Nombre</label><input id="Name">
<label>Comentario</label><input id="Comment">
<div class="row">
  <div><label>Nivel</label><input id="TeamLevel" type="number"></div>
  <div><label>Unidad favorita (id)</label><input id="FavoriteUnitId" type="number"></div>
</div>
<label>Oro</label><input id="Gold" type="number">
<div class="row">
  <div><label>Jewels gratis</label><input id="FreeJewel" type="number"></div>
  <div><label>Jewels pagados</label><input id="PaidJewel" type="number"></div>
</div>
<div class="row">
  <div><label>Stamina</label><input id="Stamina" type="number"></div>
  <div><label>Stamina máx</label><input id="MaxStamina" type="number"></div>
</div>
<button onclick="save()">Guardar</button>
<hr style="border-color:#45475a;margin:1.2rem 0">
<h1>🎒 Inventario</h1>
<button onclick="maxItems()" style="background:#a6e3a1">Maximizar todos los items</button>
<div id="msg"></div>
<script>
const fields=["Name","Comment","TeamLevel","FavoriteUnitId","Gold","FreeJewel","PaidJewel","Stamina","MaxStamina"];
let viewerId=0;
async function load(){
  const r=await fetch('/admin/account'); if(!r.ok){show('No hay cuenta',false);return;}
  const a=await r.json(); viewerId=a.viewerId; document.getElementById('vid').textContent=a.viewerId;
  for(const f of fields){const k=f.charAt(0).toLowerCase()+f.slice(1); document.getElementById(f).value=a[k];}
}
async function save(){
  const body={viewerId};
  for(const f of fields){let v=document.getElementById(f).value;
    if(["TeamLevel","FavoriteUnitId","Gold","FreeJewel","PaidJewel","Stamina","MaxStamina"].includes(f)) v=Number(v);
    body[f]=v;}
  const r=await fetch('/admin/account',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(body)});
  show(r.ok?'✅ Guardado. Recarga el juego.':'❌ Error al guardar', r.ok);
}
async function maxItems(){
  const r=await fetch('/admin/items/max',{method:'POST'});
  const j=await r.json().catch(()=>({}));
  show(r.ok?('✅ '+(j.count||0)+' items al máximo. Recarga el juego.'):'❌ Error', r.ok);
}
function show(t,ok){const m=document.getElementById('msg');m.textContent=t;m.className=ok?'ok':'err';m.style.display='block';}
load();
</script>
</body>
</html>
""";
}
