using System.Reflection;
using HarmonyLib;

namespace RWCompanion.Patches.RainMeadow;

public sealed class Pomegranate() : MeadowPatch(10)
{
    private static FieldInfo _stabbed = null!;

    protected override void Install(Harmony harmony, Assembly target)
    {
        var fruit = target.GetType("RainMeadow.OnlinePomegranateDefinition", true)!;
        _stabbed = fruit.GetField("originallyStabbed") ?? throw new MissingFieldException(fruit.FullName, "originallyStabbed");
        var serialize = fruit.BaseType?.BaseType?.GetMethod("MakeSerializedObject", BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly);
        if (_stabbed.FieldType != typeof(bool) || serialize?.ReturnType != typeof(string) ||
            fruit.GetMethod("MakeSerializedObject")?.DeclaringType != serialize.DeclaringType)
            throw new InvalidOperationException("Rain Meadow's pomegranate format has changed.");
        harmony.Patch(serialize, postfix: new HarmonyMethod(typeof(Pomegranate), nameof(RestoreFlag)));
    }

    private static void RestoreFlag(object __instance, ref string __result)
    {
        if (!_stabbed.DeclaringType!.IsInstanceOfType(__instance)) return;
        // Rain World omits this flag when writing fruit but reads it before any custom attributes.
        var fields = __result.Split(["<oA>"], StringSplitOptions.None).ToList();
        if (fields.Count < 7) return;
        fields.Insert(7, (bool)_stabbed.GetValue(__instance) ? "1" : "0");
        __result = string.Join("<oA>", fields);
    }
}
