using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using static RWCompanion.Mod.GameAccess;

namespace RWCompanion.Patches.RainMeadow;

public sealed class CoreShutdown() : MeadowPatch(42)
{
    private static Type _manager = null!;
    private static Type _color = null!;
    private static readonly ConditionalWeakTable<object, object> Pending = new();

    protected override void Install(Harmony harmony, Assembly target)
    {
        _manager = target.GetType("RainMeadow.OnlineManager", true)!;
        _color = FindType("UnityEngine.Color") ?? throw new TypeLoadException("Color");
        var script = FindType("MoreSlugcats.MSCRoomSpecificScript+RM_CORE_EnergyCell") ?? throw new TypeLoadException("RM_CORE_EnergyCell");
        var physical = target.GetType("RainMeadow.OnlinePhysicalObject", true)!;
        harmony.Patch(AccessTools.DeclaredMethod(physical, "JoinImpl"), postfix: new HarmonyMethod(typeof(CoreShutdown), nameof(ObserveRelease)));
        harmony.Patch(AccessTools.DeclaredMethod(script, "Update"),
            prefix: new HarmonyMethod(typeof(CoreShutdown), nameof(BeforeUpdate)),
            finalizer: new HarmonyMethod(typeof(CoreShutdown), nameof(AfterUpdate)));
    }

    private static object? Data(object? game) => Get(Get(Get(game, "session"), "saveState"), "miscWorldSaveData");

    private static void ObserveRelease(object __instance, object __0, object __1)
    {
        // Meadow sends the released cell to every player in the region, including those outside the core.
        if (__0.GetType().FullName != "RainMeadow.WorldSession" || Get(__1, "destroyOnAbstraction") is not false
            || Get(__instance, "apo") is not { } item || EnumValue(Get(item, "type")) != "EnergyCell"
            || Get(item, "Room") is not { } room || Text(room, "name") != "RM_CORE"
            || Get(Get(_manager, "lobby"), "gameMode")?.GetType().FullName != "RainMeadow.StoryGameMode"
            || Get(__0, "world") is not { } world || Get(world, "game") is not { } game
            || Data(game) is not { } data || Get(data, "pebblesEnergyTaken") is not false) return;

        Pending.GetValue(game, _ => new object());
        Set(data, "pebblesEnergyTaken", true);
        if (Get(world, "overseersWorldAI") is { } guide) Call(guide, "DitchDirectionGuidance");
        if (Get(room, "realizedRoom") is not { } core) return;
        foreach (var machine in Items(Get(core, "lightningMachines")))
        {
            Set(machine, "intensity", 0f);
            Set(machine, "chance", 0f);
        }
        foreach (var swirl in Items(Get(core, "energySwirls")))
        {
            Set(swirl, "Depth", 30f);
            Set(swirl, "color", Get(_color, "black"));
        }
        if (Get(core, "BeingViewed") is not true) return;
        if (Get(FindType("MoreSlugcats.MoreSlugcatsEnums+MSCSoundID"), "Core_Removed") is { } sound)
            Call(core, "PlaySound", sound);
        if (Get(FindType("SoundID"), "Zapper_Zap") is { } zap)
            Call(core, "PlaySound", zap);
        if (FindType("UnityEngine.Vector2") is not { } vector) return;
        var socket = Activator.CreateInstance(vector, 469f, 373f);
        if (FindType("ShockWave") is { } wave)
            Call(core, "AddObject", Activator.CreateInstance(wave, socket, 150f, 1f, 60, false));
        if (FindType("ElectricDeath+SparkFlash") is { } flash)
            Call(core, "AddObject", Activator.CreateInstance(flash, socket, 1.5f));
    }

    private static void BeforeUpdate(object __instance, out object? __state)
    {
        __state = null;
        if (Get(Get(__instance, "room"), "game") is not { } game || !Pending.TryGetValue(game, out _)
            || Data(game) is not { } data) return;
        // Only the socket script should see that this player still has a cell to collect.
        __state = data;
        Set(data, "pebblesEnergyTaken", false);
    }

    private static void AfterUpdate(object __instance, object? __state)
    {
        if (__state == null) return;
        if (Get(__state, "pebblesEnergyTaken") is true)
            Pending.Remove(Get(Get(__instance, "room"), "game")!);
        else Set(__state, "pebblesEnergyTaken", true);
    }
}
