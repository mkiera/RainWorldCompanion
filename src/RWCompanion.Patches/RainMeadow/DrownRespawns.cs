using System.Collections;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using static RWCompanion.Mod.GameAccess;

namespace RWCompanion.Patches.RainMeadow;

public sealed class DrownRespawns() : MeadowPatch(36)
{
    private static Type online = null!, player = null!;
    private static MethodInfo findOwner = null!, creature = null!;

    protected override void Install(Harmony harmony, Assembly target)
    {
        online = target.GetType("RainMeadow.OnlineManager", true)!;
        var hooks = target.GetType("RainMeadow.RainMeadow", true)!;
        var method = hooks.GetMethod("ArenaGameSession_PlayersStillActiveDrown", AccessTools.allDeclared)
            ?? throw new MissingMethodException(hooks.FullName, "ArenaGameSession_PlayersStillActiveDrown");
        var game = method.GetParameters()[1].ParameterType.Assembly;
        player = game.GetType("Player", true)!;
        findOwner = target.GetType("RainMeadow.ArenaHelpers", true)!
            .GetMethod("FindOnlinePlayerByFakePlayerNumber", AccessTools.allDeclared)
            ?? throw new MissingMethodException("FindOnlinePlayerByFakePlayerNumber");
        creature = target.GetType("RainMeadow.Extensions", true)!
            .GetMethod("GetOnlineCreature", [game.GetType("AbstractCreature", true)!])
            ?? throw new MissingMethodException("GetOnlineCreature");
        harmony.Patch(method, transpiler: new HarmonyMethod(typeof(DrownRespawns), nameof(AdjustCount)));
    }

    private static IEnumerable<CodeInstruction> AdjustCount(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        int sum = code.FindLastIndex(i => i.opcode == OpCodes.Add);
        if (sum < 2 || sum + 1 >= code.Count || code[sum - 2].opcode != OpCodes.Ldloc_0
            || code[sum - 1].opcode != OpCodes.Ldloc_3 || code[sum + 1].opcode != OpCodes.Ret)
            throw new InvalidOperationException("Drown respawn count changed.");

        code.InsertRange(sum, [
            new CodeInstruction(OpCodes.Ldarg_2),
            new CodeInstruction(OpCodes.Ldloc_1),
            new CodeInstruction(OpCodes.Ldloc_2),
            new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(DrownRespawns), nameof(Respawns)))
        ]);
        return code;
    }

    private static int Respawns(int original, object session, object arena, object drown)
    {
        var lobby = Get(online, "lobby");
        if (!ReferenceEquals(Get(lobby, "gameMode"), arena)) return original;

        // Stock guests still test for zero active players after the host opens the results overlay.
        if (Get(lobby, "isOwner") is true)
        {
            if (Get(online, "players") is not IList { Count: 1 } players || Get(players[0], "isMe") is not true)
                return original;
        }
        else if (Get(arena, "hostLoadedOverlay") is not true) return original;

        var sitting = Get(session, "arenaSitting");
        if (Get(sitting, "players") is not IList seats || Get(session, "Players") is not IList avatars ||
            Get(arena, "playersQuitMidRound") is not List<ushort> quit ||
            Get(Get(session, "GameTypeSetup"), "spearsHitPlayers") is not bool individual ||
            Get(drown, "respCost") is not int cost) return original;

        int count = 0;
        int? teamScore = null;
        foreach (object seat in seats)
        {
            var owner = findOwner.Invoke(null, [arena, Get(seat, "playerNumber")]);
            if (owner == null || Get(owner, "inLobbyId") is not ushort id || quit.Contains(id)) continue;
            if (IsActive(avatars, owner)) continue;
            int score = individual ? (int)Get(seat, "score")!
                : teamScore ??= (int)Call(drown, "CalculateTeamScore", arena, sitting)!;
            if (score >= cost) count++;
        }
        return count;
    }

    private static bool IsActive(IList avatars, object owner)
    {
        foreach (object avatar in avatars)
        {
            if (avatar == null || !ReferenceEquals(Get(creature.Invoke(null, [avatar]), "owner"), owner)) continue;
            if (Get(Get(avatar, "state"), "alive") is not true) return false;
            var body = Get(avatar, "realizedCreature");
            return !player.IsInstanceOfType(body) ||
                (Get(body, "dangerGrasp") == null && Get(body, "slatedForDeletetion") is false);
        }
        return false;
    }
}
