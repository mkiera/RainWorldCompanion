using System.Reflection;
using HarmonyLib;

namespace RWCompanion.Mod;

internal static class LocalSaveHook
{
    private static Harmony? _harmony;
    private static Func<bool>? _enabled;
    private static PropertyInfo _filename = null!;
    private static PropertyInfo _readError = null!;
    private static LocalSaveProtection _protection = null!;

    internal static void Install(Func<bool> enabled, Action<string> warn)
    {
        _enabled = enabled;
        if (_harmony != null) return;
        var harmony = new Harmony("rwcompanion.localsaves");
        try
        {
            const BindingFlags methods = BindingFlags.Instance | BindingFlags.NonPublic;
            var type = GameAccess.FindType("Kittehface.Framework20.UserData+OperableFile");
            var read = type?.GetMethod("Deserialize", methods, null, [typeof(byte[])], null);
            var write = type?.GetMethod("Serialize", methods, null, Type.EmptyTypes, null);
            var checksum = GameAccess.FindType("RWCustom.Custom")?.GetMethod("Md5Sum", [typeof(string)]);
            if (read == null || write?.ReturnType != typeof(byte[]) || checksum == null
                || type?.GetProperty("filename") is not { } filename || type.GetProperty("executeReadError") is not { } readError)
                throw new MissingMemberException("Rain World's save methods were not found.");

            // The game reads and writes on worker threads, outside the main thread's GameAccess cache.
            _filename = filename;
            _readError = readError;
            _protection = new LocalSaveProtection((Func<string, string>)checksum.CreateDelegate(typeof(Func<string, string>)));
            harmony.Patch(write, postfix: Patch(nameof(AfterSerialize)));
            harmony.Patch(read, prefix: Patch(nameof(BeforeDeserialize)), postfix: Patch(nameof(AfterDeserialize)));
            _harmony = harmony;
        }
        catch (Exception exception)
        {
            harmony.UnpatchSelf();
            warn("Local save protection is unavailable: " + exception.GetBaseException().Message);
        }
    }

    private static HarmonyMethod Patch(string name) =>
        new(typeof(LocalSaveHook).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic));

    internal static void Uninstall()
    {
        _harmony?.UnpatchSelf();
        _harmony = null;
        _enabled = null;
    }

    private static bool Protect(object file) =>
        _enabled?.Invoke() == true && LocalSaveProtection.IsLocal(_filename.GetValue(file) as string);

    private static void BeforeDeserialize(object __instance, ref byte[] __0, out bool __state)
    {
        __state = Protect(__instance);
        if (__state) __0 = _protection.BeginRead(__instance, __0);
    }

    private static void AfterDeserialize(object __instance, bool __state)
    {
        if (__state && _readError.GetValue(__instance) == null) _protection.ReadSucceeded(__instance);
    }

    private static void AfterSerialize(object __instance, ref byte[] __result)
    {
        if (__result != null && Protect(__instance)) __result = _protection.PrepareWrite(__instance, __result);
    }
}
