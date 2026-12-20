using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RWCompanion.Mod;

namespace RWCompanion.Patches.RainMeadow;

public sealed class FrogDrain() : MeadowPatch(14)
{
    protected override void Install(Harmony harmony, Assembly target)
    {
        var meadow = target.GetType("RainMeadow.RainMeadow", true)!;
        var state = target.GetType("RainMeadow.RealizedPlayerState", true)!;
        harmony.Patch(AccessTools.DeclaredMethod(meadow, "Player_SetMalnourished"),
            transpiler: new HarmonyMethod(typeof(FrogDrain), nameof(UpdatePlayerStats)));
        harmony.Patch(AccessTools.DeclaredMethod(state, "ReadTo"),
            transpiler: new HarmonyMethod(typeof(FrogDrain), nameof(ReadFlags)));
    }

    private static IEnumerable<CodeInstruction> UpdatePlayerStats(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        if (code.Count != 27 || code[0].opcode != OpCodes.Ldarg_1 ||
            code[4].operand is not MethodInfo { Name: "Invoke", DeclaringType.Name: "orig_SetMalnourished" } ||
            code[5].operand is not FieldInfo { Name: "lobby" } ||
            code[10].operand is not FieldInfo { Name: "slugcatStatsPerPlayer" } ||
            code[25].operand is not MethodInfo { Name: "Add" })
            throw new InvalidOperationException("Rain Meadow's player stats update has changed.");

        // Vanilla updates the online player's stats using flags from the shared session. Restore the player's own flags afterward.
        return
        [
            code[5], code[10], code[1].Clone(), code[2].Clone(), code[3].Clone(),
            CodeInstruction.Call(typeof(FrogDrain), nameof(PrepareStats)),
            .. code.Take(5),
            CodeInstruction.Call(typeof(FrogDrain), nameof(RestoreFlags)),
            code.Last()
        ];
    }

    private static (object? Stats, bool Starving, bool Drained) PrepareStats(object? lobby, object table, object player, bool value, bool fromCreature)
    {
        if (lobby == null || GameAccess.Get(player, "isNPC") is true) return default;
        var previous = GameAccess.Get(player, "slugcatStats");
        bool starving = fromCreature ? GameAccess.Get(previous, "malnourished") is true : value;
        bool drained = fromCreature ? value : value && GameAccess.Get(previous, "malnourishedByCreature") is true;
        var type = table.GetType().GetGenericArguments()[1];
        var stats = Activator.CreateInstance(type, GameAccess.Get(player, "SlugCatClass"), starving || drained);
        GameAccess.Call(table, "Remove", player);
        GameAccess.Call(table, "Add", player, stats);
        return (stats, starving, drained);
    }

    private static void RestoreFlags((object? Stats, bool Starving, bool Drained) state)
    {
        if (state.Stats is not { } stats) return;
        GameAccess.Set(stats, "malnourished", state.Starving);
        GameAccess.Set(stats, "malnourishedByCreature", state.Drained);
        var food = state.Starving ? GameAccess.Get(stats, "maxFood")
            : GameAccess.Get(GameAccess.Call(stats.GetType(), "SlugcatFoodMeter", GameAccess.Get(stats, "name")), "y");
        GameAccess.Set(stats, "foodToHibernate", food);
    }

    private static IEnumerable<CodeInstruction> ReadFlags(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        int set = code.FindIndex(i => i.operand is MethodInfo { Name: "SetMalnourished", DeclaringType.Name: "Player" });
        if (set < 5 || code[set - 5].operand is not FieldInfo { Name: "malnourishedState" })
            throw new InvalidOperationException("Rain Meadow's player food flags have changed.");
        code[set] = CodeInstruction.Call(typeof(FrogDrain), nameof(ApplyFlags));
        return code;
    }

    private static void ApplyFlags(object player, bool starving, bool drained)
    {
        if (GameAccess.Get(GameAccess.Get(player, "slugcatStats"), "malnourished") is bool old && old != starving)
            GameAccess.Call(player, "SetMalnourished", starving, false);
        if (GameAccess.Get(GameAccess.Get(player, "slugcatStats"), "malnourishedByCreature") is bool prior && prior != drained)
            GameAccess.Call(player, "SetMalnourished", drained, true);
    }
}
