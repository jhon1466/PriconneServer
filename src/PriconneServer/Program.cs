using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using PriconneServer;
using PriconneServer.Data;

// Servidor privado PCR — modo JSON (el cliente, con el plugin, envía/recibe JSON en base64).
// Usa semillas capturadas como plantilla y sobreescribe los campos del jugador desde users.db.

var builder = WebApplication.CreateBuilder(args);

// Puerto por defecto 5080 (el que redirige el plugin) si no se especifica otro.
if (string.IsNullOrEmpty(builder.Configuration["urls"])
    && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ASPNETCORE_URLS")))
{
    builder.WebHost.UseUrls("http://0.0.0.0:5080");
}

string userDbPath = Path.GetFullPath(builder.Configuration["UserDbPath"]
    ?? Path.Combine(AppContext.BaseDirectory, "users.db"));
builder.Services.AddDbContextFactory<UserDb>(o => o.UseSqlite($"Data Source={userDbPath}"));
builder.Services.AddSingleton<AccountService>();
builder.Services.AddSingleton<MasterService>();
builder.Services.AddSingleton<StateStore>();

var app = builder.Build();
var log = app.Logger;
string seedDir = Path.Combine(AppContext.BaseDirectory, "seed");

using (var scope = app.Services.CreateScope())
{
    var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<UserDb>>();
    using var db = factory.CreateDbContext();
    db.Database.EnsureCreated();
    AccountSeeder.EnsureSeedAccount(db, seedDir, log);
}
log.LogInformation("seed = {Dir}", seedDir);
log.LogInformation("users.db = {Path}", userDbPath);

var accounts = app.Services.GetRequiredService<AccountService>();
var master = app.Services.GetRequiredService<MasterService>();
var state = app.Services.GetRequiredService<StateStore>();

// Panel web de edición de cuenta (rutas /admin*, antes del catch-all).
AdminPanel.Map(app, accounts, state);

app.MapPost("/{**path}", async (HttpRequest req, HttpResponse res, string path) =>
{
    using var bms = new MemoryStream();
    await req.Body.CopyToAsync(bms);
    byte[] rawBody = bms.ToArray();

    string reqJson;
    try { reqJson = Encoding.UTF8.GetString(Convert.FromBase64String(Encoding.ASCII.GetString(rawBody).Trim())); }
    catch { reqJson = Encoding.UTF8.GetString(rawBody); }

    long viewerId = JsonHelpers.ExtractViewerId(reqJson);
    log.LogInformation("--> /{Path}  viewer={Viewer}", path, viewerId);

    // Volcado de peticiones para implementar persistencia de cada acción.
    if (builder.Configuration["DumpRequests"] != "0")
    {
        try
        {
            string rdir = Path.Combine(AppContext.BaseDirectory, "requests");
            Directory.CreateDirectory(rdir);
            string fn = path.Trim('/').Replace("/", "__") + ".json";
            File.WriteAllText(Path.Combine(rdir, fn), reqJson);
        }
        catch { }
    }

    string respJson = await ResponseBuilder.BuildAsync(
        path.Trim('/'), viewerId, reqJson, seedDir, accounts, master, state, log);

    byte[] respBody = Encoding.ASCII.GetBytes(Convert.ToBase64String(Encoding.UTF8.GetBytes(respJson)));
    res.ContentType = "application/octet-stream";
    await res.Body.WriteAsync(respBody);
});

app.MapGet("/", () => "PriconneServer (JSON+DB) activo");

try
{
    app.Run();
}
catch (Exception ex)
{
    // Evita que la ventana se cierre al instante: muestra el error y espera.
    Console.ForegroundColor = ConsoleColor.Red;
    if (ex is System.IO.IOException || ex.InnerException is System.Net.Sockets.SocketException)
    {
        Console.WriteLine();
        Console.WriteLine("==================================================");
        Console.WriteLine(" El servidor NO pudo arrancar: el puerto 5080 ya");
        Console.WriteLine(" esta en uso. Probablemente YA tienes el servidor");
        Console.WriteLine(" corriendo en otra ventana. No hace falta abrir otro.");
        Console.WriteLine("==================================================");
    }
    else
    {
        Console.WriteLine();
        Console.WriteLine("El servidor fallo al arrancar:");
        Console.WriteLine(ex);
    }
    Console.ResetColor();
    Console.WriteLine();
    Console.WriteLine("Pulsa una tecla para cerrar...");
    try { Console.ReadKey(); } catch { System.Threading.Thread.Sleep(8000); }
}
