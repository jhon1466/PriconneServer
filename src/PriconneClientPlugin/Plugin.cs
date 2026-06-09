using System;
using System.IO;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Unity.IL2CPP;
using BepInEx.Logging;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;

namespace PriconneClientPlugin;

/// <summary>
/// Plugin BepInEx del servidor privado de PCR.
///
/// - Captura: vuelca el plaintext JSON de cada petición/respuesta y el path.
/// - Modo servidor privado (configurable): redirige la URL a nuestro servidor y
///   hace BYPASS del cifrado coneshell (Pack/Unpack pasan el JSON en claro), de modo
///   que el servidor .NET nunca necesita replicar el cifrado nativo.
/// </summary>
[BepInPlugin(Guid, "Priconne Private Server Client", "0.2.0")]
public sealed class Plugin : BasePlugin
{
    public const string Guid = "priconne.privateserver.client";

    internal static ManualLogSource Logger;
    internal static string DumpDir;

    internal static bool PrivateEnabled;
    internal static bool DumpEnabled;
    internal static bool SkipDownloads;
    internal static string OfficialOrigin;
    internal static string PrivateOrigin;

    // Path de la petición en curso (lo fija set_url, lo usa Unpack para nombrar el seed).
    internal static string LastPath;

    private static int _seq;

    public override void Load()
    {
        Logger = base.Log;

        PrivateEnabled = Config.Bind("PrivateServer", "Enabled", true,
            "Redirige el tráfico al servidor privado y bypassea el cifrado coneshell.").Value;
        PrivateOrigin = Config.Bind("PrivateServer", "BaseUrl", "http://127.0.0.1:5080",
            "URL base del servidor privado (sin barra final).").Value.TrimEnd('/');
        OfficialOrigin = Config.Bind("PrivateServer", "OfficialOrigin", "https://api-priconne-redive.cygames.jp",
            "Origen oficial a reemplazar en las URLs.").Value.TrimEnd('/');
        DumpEnabled = Config.Bind("Capture", "DumpPlaintext", true,
            "Vuelca a disco el JSON en claro de cada petición/respuesta.").Value;
        SkipDownloads = Config.Bind("Experimental", "SkipDownloads", false,
            "Hace creer al cliente que no hay assets que descargar (para desbloquear personajes nuevos).").Value;

        DumpDir = Path.Combine(Paths.GameRootPath, "priconne_capture");
        Directory.CreateDirectory(DumpDir);
        Logger.LogInfo($"PrivateEnabled={PrivateEnabled} BaseUrl={PrivateOrigin} Dump={DumpEnabled}");
        Logger.LogInfo($"Captura en: {DumpDir}");

        var harmony = new HarmonyLib.Harmony(Guid);
        try
        {
            harmony.PatchAll(typeof(ConeshellPatches));
            harmony.PatchAll(typeof(NetworkPatches));
            if (SkipDownloads)
            {
                try { harmony.PatchAll(typeof(DownloadPatches)); Logger.LogInfo("SkipDownloads ON"); }
                catch (Exception ex) { Logger.LogError($"DownloadPatches: {ex}"); }
            }
            Logger.LogInfo("Hooks instalados.");
        }
        catch (Exception ex)
        {
            Logger.LogError($"Error instalando hooks: {ex}");
        }
    }

    internal static void Dump(string tag, byte[] data, string note = null)
    {
        if (!DumpEnabled) return;
        try
        {
            int n = System.Threading.Interlocked.Increment(ref _seq);
            File.WriteAllBytes(Path.Combine(DumpDir, $"{n:D5}_{tag}.bin"), data ?? Array.Empty<byte>());
            Logger.LogInfo($"[{n:D5}] {tag} {data?.Length ?? 0}B {note}");
        }
        catch (Exception ex) { Logger.LogWarning($"Dump falló: {ex.Message}"); }
    }

    internal static byte[] ToManaged(Il2CppStructArray<byte> arr)
        => arr == null ? Array.Empty<byte>() : (byte[])arr;

    // Escribe clean_seeds/<LastPath>.json con la respuesta, quedándose con la más grande.
    internal static void SaveCleanSeed(byte[] json)
    {
        try
        {
            string path = LastPath;
            if (string.IsNullOrEmpty(path) || json == null || json.Length == 0 || json[0] != (byte)'{')
                return;
            string dir = Path.Combine(DumpDir, "clean_seeds");
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, path.Replace("/", "__") + ".json");
            if (!File.Exists(file) || new FileInfo(file).Length < json.Length)
            {
                File.WriteAllBytes(file, json);
                Logger.LogInfo($"seed {path} ({json.Length}B)");
            }
        }
        catch (Exception ex) { Logger.LogWarning($"clean seed: {ex.Message}"); }
    }
}

/// <summary>Hooks del cifrado nativo coneshell.</summary>
internal static class ConeshellPatches
{
    // Pack(plainText) -> packed (cifra la PETICIÓN). En modo privado: devolver el JSON en claro.
    [HarmonyPatch(typeof(Coneshell.Network), nameof(Coneshell.Network.Pack))]
    [HarmonyPrefix]
    private static bool PackPrefix(Il2CppStructArray<byte> plainText, ref Il2CppStructArray<byte> __result)
    {
        Plugin.Dump("req_plain", Plugin.ToManaged(plainText));
        if (!Plugin.PrivateEnabled) return true;     // ejecutar coneshell normal
        __result = plainText;                         // bypass: enviar JSON en claro
        return false;
    }

    // Unpack(packed) -> plain (descifra la RESPUESTA). En modo privado: tratar la entrada como JSON en claro.
    [HarmonyPatch(typeof(Coneshell.Network), nameof(Coneshell.Network.Unpack))]
    [HarmonyPrefix]
    private static bool UnpackPrefix(Il2CppStructArray<byte> packedBytes, ref Il2CppStructArray<byte> __result)
    {
        if (Plugin.PrivateEnabled)
        {
            __result = packedBytes;                   // bypass: la respuesta ya es JSON plano
            Plugin.SaveCleanSeed(Plugin.ToManaged(packedBytes));
            return false;
        }
        return true;
    }

    // Cuando NO hay bypass, capturar igualmente el plaintext de respuesta.
    [HarmonyPatch(typeof(Coneshell.Network), nameof(Coneshell.Network.Unpack))]
    [HarmonyPostfix]
    private static void UnpackPostfix(Il2CppStructArray<byte> __result)
    {
        if (!Plugin.PrivateEnabled)
            Plugin.SaveCleanSeed(Plugin.ToManaged(__result));
    }
}

/// <summary>Experimental: hacer creer que no hay descargas pendientes (desbloquear chars).</summary>
internal static class DownloadPatches
{
    private const string T = "Elements.DownloadManager";

    [HarmonyPatch(typeof(Elements.DownloadManager), nameof(Elements.DownloadManager.IsNeedDownload))]
    [HarmonyPostfix]
    private static void NoNeed(ref bool __result) => __result = false;

    [HarmonyPatch(typeof(Elements.DownloadManager), nameof(Elements.DownloadManager.IsNeedDownloadDiffList))]
    [HarmonyPostfix]
    private static void NoNeedDiff(ref bool __result) => __result = false;

    [HarmonyPatch(typeof(Elements.DownloadManager), nameof(Elements.DownloadManager.IsExistDownloadAssetBundle))]
    [HarmonyPostfix]
    private static void NoBundle(ref bool __result) => __result = false;

    [HarmonyPatch(typeof(Elements.DownloadManager), nameof(Elements.DownloadManager.IsForegroundDownloadExecuting))]
    [HarmonyPostfix]
    private static void NoFg(ref bool __result) => __result = false;
}

/// <summary>Hook de URL: registra el path y, en modo privado, redirige al servidor propio.</summary>
internal static class NetworkPatches
{
    [HarmonyPatch(typeof(Cute.NetworkTask), nameof(Cute.NetworkTask.CreateBody))]
    [HarmonyPostfix]
    private static void CreateBodyPostfix(Cute.NetworkTask __instance)
    {
        try
        {
            // Fija el path de la petición en curso (lo usa Unpack para nombrar el seed).
            string p = __instance.Path;
            if (!string.IsNullOrEmpty(p) && p != "none" && p.Contains("/"))
                Plugin.LastPath = p;
            File.AppendAllText(Path.Combine(Plugin.DumpDir, "_urls.txt"),
                $"{DateTime.Now:HH:mm:ss}  {__instance.Path}\t{__instance.Url}\n");
        }
        catch { }
    }

    // Diagnóstico: vuelca los headers HTTP de petición (versión de app/recursos, etc.).
    [HarmonyPatch(typeof(Cute.NetworkTask), nameof(Cute.NetworkTask.PrepareHeaders))]
    [HarmonyPostfix]
    private static void PrepareHeadersPostfix(Cute.NetworkTask __instance,
        Il2CppSystem.Collections.Generic.Dictionary<string, string> __result)
    {
        try
        {
            var sb = new System.Text.StringBuilder();
            sb.Append(__instance.Path).Append("  ");
            if (__result != null)
            {
                var e = __result.GetEnumerator();
                while (e.MoveNext())
                    sb.Append(e.Current.Key).Append('=').Append(e.Current.Value).Append("  ");
            }
            File.AppendAllText(Path.Combine(Plugin.DumpDir, "_headers.txt"), sb.ToString() + "\n");
        }
        catch (Exception ex) { Plugin.Logger.LogWarning($"hdr dump: {ex.Message}"); }
    }

    // Redirección PRINCIPAL: reescribe la URL real en el setter de UnityWebRequest.url.
    // Captura todas las peticiones independientemente de cómo se construya la URL.
    [HarmonyPatch(typeof(UnityEngine.Networking.UnityWebRequest), "set_url")]
    [HarmonyPrefix]
    private static void SetUrlPrefix(ref string value)
    {
        if (Plugin.PrivateEnabled && !string.IsNullOrEmpty(value)
            && value.StartsWith(Plugin.OfficialOrigin, StringComparison.OrdinalIgnoreCase))
        {
            string nu = Plugin.PrivateOrigin + value.Substring(Plugin.OfficialOrigin.Length);
            Plugin.Logger.LogInfo($"redirect {value} -> {nu}");
            value = nu;
        }
    }
}
