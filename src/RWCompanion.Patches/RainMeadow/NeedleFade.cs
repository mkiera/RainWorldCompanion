using System.Linq.Expressions;
using System.Reflection;
using HarmonyLib;

namespace RWCompanion.Patches.RainMeadow;

public sealed class NeedleFade() : MeadowPatch(12)
{
    private static Func<object, bool> _isLocal = null!;

    protected override void Install(Harmony harmony, Assembly target)
    {
        var spear = Type.GetType("Spear, Assembly-CSharp", true)!;
        var update = spear.GetMethod("Update", [typeof(bool)]);
        if (update?.DeclaringType != spear) throw new MissingMethodException(spear.FullName, "Update");
        var extensions = target.GetType("RainMeadow.Extensions", true)!;
        var physicalObject = spear.Assembly.GetType("PhysicalObject", true)!;
        var isLocal = extensions.GetMethod("IsLocal", [physicalObject])
            ?? throw new MissingMethodException(extensions.FullName, "IsLocal");
        var instance = Expression.Parameter(typeof(object));
        _isLocal = Expression.Lambda<Func<object, bool>>(
            Expression.Call(isLocal, Expression.Convert(instance, physicalObject)), instance).Compile();
        harmony.Patch(update, prefix: new HarmonyMethod(typeof(NeedleFade), nameof(HoldFade)));
    }

    private static void HoldFade(object __instance, bool ___spearmasterNeedle, bool ___spearmasterNeedle_hasConnection,
        ref int ___spearmasterNeedle_fadecounter, int ___spearmasterNeedle_fadecounter_max)
    {
        if (___spearmasterNeedle && ___spearmasterNeedle_hasConnection && !_isLocal(__instance))
            ___spearmasterNeedle_fadecounter = ___spearmasterNeedle_fadecounter_max;
    }
}
