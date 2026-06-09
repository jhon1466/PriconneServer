using System.Reflection;

// Inspecciona tipos del Assembly-CSharp.dll dumpeado (interop) para localizar puntos de hook.
// Uso: MetaInspect <ruta interop dir> <substring tipo> [substring2 ...]

string interopDir = args.Length > 0 ? args[0]
    : @"C:\Users\jhon\priconner\BepInEx\interop";
string[] filters = args.Length > 1 ? args[1..] : new[] { "ApiManager", "Coneshell", "NetworkManager" };

string coreDir = Path.Combine(Path.GetDirectoryName(interopDir.TrimEnd('\\', '/'))!, "core");
var dlls = Directory.GetFiles(interopDir, "*.dll").ToList();
if (Directory.Exists(coreDir)) dlls.AddRange(Directory.GetFiles(coreDir, "*.dll"));
string dotnetDir = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(interopDir.TrimEnd('\\', '/'))!)!, "dotnet");
if (Directory.Exists(dotnetDir)) dlls.AddRange(Directory.GetFiles(dotnetDir, "*.dll"));
// runtime del propio MetaInspect como respaldo para System.* base
dlls.AddRange(Directory.GetFiles(System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory(), "*.dll"));
dlls = dlls.GroupBy(Path.GetFileName).Select(g => g.First()).ToList();
var resolver = new PathAssemblyResolver(dlls);
using var mlc = new MetadataLoadContext(resolver, coreAssemblyName: "System.Private.CoreLib");

var asm = mlc.LoadFromAssemblyPath(Path.Combine(interopDir, "Assembly-CSharp.dll"));

Type[] types;
try { types = asm.GetTypes(); }
catch (ReflectionTypeLoadException ex) { types = ex.Types.Where(t => t != null).ToArray()!; }

foreach (var t in types)
{
    string full = t.FullName ?? t.Name;
    if (!filters.Any(f => full.Contains(f, StringComparison.OrdinalIgnoreCase)))
        continue;
    if (full.Contains("<") || full.Contains("d__") || full.Contains("DisplayClass"))
        continue;

    Console.WriteLine($"\n==================== {full} ====================");
    Console.WriteLine("-- FIELDS --");
    foreach (var fld in t.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static))
    {
        if (fld.Name.StartsWith("NativeFieldInfoPtr") || fld.Name.StartsWith("NativeMethodInfoPtr")) continue;
        Console.WriteLine($"   {fld.FieldType.Name} {fld.Name}");
    }
    Console.WriteLine("-- METHODS --");
    foreach (var m in t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
    {
        string ps = string.Join(", ", m.GetParameters().Select(p => $"{p.ParameterType.Name} {p.Name}"));
        Console.WriteLine($"   {m.ReturnType.Name} {m.Name}({ps})");
    }
}
