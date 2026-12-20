using System.Collections;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RWCompanion.Mod;

namespace RWCompanion.Patches.RainMeadow;

public sealed class WatcherWarpMap() : MeadowPatch(16)
{
    protected override void Install(Harmony harmony, Assembly target)
    {
        var meadow = target.GetType("RainMeadow.RainMeadow", true)!;
        foreach (var hook in new[] { "ctor", "StepRegion", "InitiateRegionSwitch", "Update", "Singal_ClientLoadGameNormally" })
        {
            var method = AccessTools.DeclaredMethod(meadow, "FastTravelScreen_" + hook)
                ?? throw new MissingMethodException(meadow.FullName, hook);
            harmony.Patch(method,
                postfix: hook == "ctor" ? new HarmonyMethod(typeof(WatcherWarpMap), nameof(PrepareMap)) : null,
                transpiler: new HarmonyMethod(typeof(WatcherWarpMap), nameof(KeepPassageRulesOffWarpScreen)));
        }
    }

    private static IEnumerable<CodeInstruction> KeepPassageRulesOffWarpScreen(IEnumerable<CodeInstruction> instructions,
        ILGenerator generator, MethodBase original)
    {
        var code = instructions.ToList();
        var screen = original.GetParameters()[1].ParameterType;
        var warp = AccessTools.PropertyGetter(screen, "IsWarpFastTravelScreen");
        int check = code.FindIndex(i => i.opcode == OpCodes.Call && i.operand is MethodInfo { Name: "isStoryMode" });
        if (warp == null || check <= 0 || check + 1 >= code.Count ||
            code[check - 1].opcode != OpCodes.Ldloca_S && code[check - 1].opcode != OpCodes.Ldloca)
            throw new InvalidOperationException("Rain Meadow's passage checks have changed.");

        // Each callback needs the same result as isStoryMode(out story) returning false with a null story.
        var passage = generator.DefineLabel();
        var resume = generator.DefineLabel();
        code[check].labels.Add(passage);
        code[check + 1].labels.Add(resume);
        code.InsertRange(check, [
            new(OpCodes.Ldarg_2),
            new(OpCodes.Callvirt, warp),
            new(OpCodes.Brfalse, passage),
            new(OpCodes.Ldnull),
            new(OpCodes.Stind_Ref),
            new(OpCodes.Ldc_I4_0),
            new(OpCodes.Br, resume)
        ]);
        return code;
    }

    private static void PrepareMap(object __instance, object self, object manager)
    {
        var screen = self;
        if (GameAccess.Get(screen, "IsWarpFastTravelScreen") is not true ||
            GameAccess.Get(GameAccess.Get(screen, "mapData"), "discoveredWarpRegions") != null) return;
        var meadow = __instance.GetType().Assembly;
        var lobby = GameAccess.Get(meadow.GetType("RainMeadow.OnlineManager"), "lobby");
        if (meadow.GetType("RainMeadow.StoryGameMode")?.IsInstanceOfType(GameAccess.Get(lobby, "gameMode")) != true) return;

        // ProcessManager keeps the outgoing game here until it hands control to the new screen.
        var game = GameAccess.Get(manager, "oldProcess");
        var save = GameAccess.Get(GameAccess.Get(game, "GetStorySession"), "saveState");
        var world = GameAccess.Get(GameAccess.Get(game, "overWorld"), "activeWorld");
        if (save == null || GameAccess.EnumValue(GameAccess.Get(game, "StoryCharacter")) != "Watcher" ||
            GameAccess.Get(world, "name") is not string region || GameAccess.Get(game, "rainWorld") is not { } rainWorld) return;
        var mapType = AccessTools.Field(screen.GetType(), "mapData").FieldType;
        var map = Activator.CreateInstance(mapType, null, rainWorld)!;
        GameAccess.Set(map, "regionName", region);
        GameAccess.Call(map, "InitWarpData", save);
        GameAccess.Set(screen, "mapData", map);
        GameAccess.Set(screen, "warpPointModeAvailable", GameAccess.Get(map, "discoveredWarpRegions") is ICollection { Count: > 0 });
    }
}
