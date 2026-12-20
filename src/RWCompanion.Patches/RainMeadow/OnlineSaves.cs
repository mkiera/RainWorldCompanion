using System.Reflection;
using HarmonyLib;
using RWCompanion.Mod;

namespace RWCompanion.Patches.RainMeadow;

internal static class OnlineSlot
{
    // Rain World performs save operations on worker threads outside GameAccess's main-thread cache.
    internal static readonly Type FileType = Type.GetType("Kittehface.Framework20.UserData+OperableFile, Assembly-CSharp-firstpass", true)!;
    private static readonly PropertyInfo Name = Property("filename");
    private static readonly PropertyInfo Error = Property("executeReadError");

    internal static PropertyInfo Property(string name) => FileType.GetProperty(name) is { } p && p.PropertyType == typeof(string)
        ? p : throw new MissingMemberException(FileType.FullName, name);

    internal static string? FileName(object file) =>
        Name.GetValue(file) is string name && name is "online_sav" or "online_sav2" or "online_sav3" ? name : null;

    internal static bool ReadFailed(object file) => Error.GetValue(file) != null;

    internal static MethodInfo Method(string name, Type result, params Type[] parameters)
    {
        var method = FileType.GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance, null, parameters, null);
        return method?.ReturnType == result ? method : throw new MissingMethodException(FileType.FullName, name);
    }
}

public sealed class OnlineSlotWrite() : MeadowPatch(2)
{
    private static PropertyInfo _baseDirectory = null!;
    private static Func<string> _persistentDataPath = null!;

    protected override void Install(Harmony harmony, Assembly target)
    {
        _baseDirectory = OnlineSlot.Property("overrideBaseDir");
        var path = OnlineSlot.FileType.DeclaringType!.GetMethod("GetPersistentDataPath", Type.EmptyTypes)
            ?? throw new MissingMethodException("Rain World's save directory is unavailable.");
        _persistentDataPath = (Func<string>)path.CreateDelegate(typeof(Func<string>));
        var write = OnlineSlot.Method("Write_Default", typeof(void), typeof(byte[]), typeof(string));
        harmony.Patch(write, prefix: new HarmonyMethod(typeof(OnlineSlotWrite), nameof(Write)) { priority = Priority.Last });
    }

    private static bool Write(object __instance, byte[] __0, string __1, bool __runOriginal)
    {
        if (!__runOriginal || OnlineSlot.FileName(__instance) is not { } name) return __runOriginal;
        var directory = (string?)_baseDirectory.GetValue(__instance) ?? Path.Combine(Path.GetFullPath(_persistentDataPath()), __1);
        OnlineSlotWriter.Write(directory, name, __0, OnlineSlot.ReadFailed(__instance));
        return false;
    }
}

public sealed class OnlineSaveReferences() : MeadowPatch(3)
{
    private static LocalSaveProtection _protection = null!;

    protected override void Install(Harmony harmony, Assembly target)
    {
        var checksum = Type.GetType("RWCustom.Custom, Assembly-CSharp", true)!.GetMethod("Md5Sum", [typeof(string)])
            ?? throw new MissingMethodException("Rain World's save checksum method is unavailable.");
        _protection = new LocalSaveProtection((Func<string, string>)checksum.CreateDelegate(typeof(Func<string, string>)));
        var read = OnlineSlot.Method("Deserialize", typeof(void), typeof(byte[]));
        var write = OnlineSlot.Method("Serialize", typeof(byte[]));
        harmony.Patch(write, postfix: new HarmonyMethod(typeof(OnlineSaveReferences), nameof(AfterWrite)));
        harmony.Patch(read, prefix: new HarmonyMethod(typeof(OnlineSaveReferences), nameof(BeforeRead)),
            postfix: new HarmonyMethod(typeof(OnlineSaveReferences), nameof(AfterRead)));
    }

    private static void BeforeRead(object __instance, ref byte[] __0, out bool __state)
    {
        __state = OnlineSlot.FileName(__instance) != null;
        if (__state) __0 = _protection.BeginRead(__instance, __0);
    }

    private static void AfterRead(object __instance, bool __state)
    {
        if (__state && !OnlineSlot.ReadFailed(__instance)) _protection.ReadSucceeded(__instance);
    }

    private static void AfterWrite(object __instance, ref byte[] __result)
    {
        if (__result != null && OnlineSlot.FileName(__instance) != null)
            __result = _protection.PrepareWrite(__instance, __result);
    }
}
