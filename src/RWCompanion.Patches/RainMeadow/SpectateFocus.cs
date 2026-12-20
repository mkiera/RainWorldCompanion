using System.Reflection;
using HarmonyLib;
using static RWCompanion.Mod.GameAccess;

namespace RWCompanion.Patches.RainMeadow;

public sealed class SpectateFocus() : MeadowPatch(20)
{
    protected override void Install(Harmony harmony, Assembly target)
    {
        var overlay = target.GetType("RainMeadow.SpectatorOverlay", true)!;
        var update = AccessTools.DeclaredMethod(overlay, "Update", Type.EmptyTypes)
            ?? throw new MissingMethodException(overlay.FullName, "Update");
        harmony.Patch(update, postfix: new HarmonyMethod(typeof(SpectateFocus), nameof(Focus)));
    }

    private static void Focus(object __instance)
    {
        var menu = __instance;
        if (Get(menu, "selectedObject") != null || Get(menu, "forceNonMouseSelectFreeze") is true
            || Get(Get(menu, "manager"), "menuesMouseMode") is not false) return;
        var input = Get(menu, "input");
        if (Get(input, "gamePad") is not true || Get(menu, "playerScroller") is not { } list) return;

        // Jump also confirms a selection while the player can still move.
        bool navigating = Get(input, "y") is int y && y != 0 && !Equals(y, Get(Get(menu, "lastInput"), "y"))
            && Get(input, "x") is 0 && Get(input, "jmp") is false;
        if (!navigating)
        {
            var meadow = menu.GetType().Assembly.GetType("RainMeadow.RainMeadow");
            var option = Get(Get(meadow, "rainMeadowOptions"), "StopMovementWhileSpectateOverlayActive");
            if (Get(option, "Value") is not true) return;
        }

        var selection = Items(Get(menu, "PlayerButtons")).FirstOrDefault(button =>
            Get(Get(button, "buttonBehav"), "greyedOut") is false && Get(button, "CurrentlySelectableNonMouse") is true
            && Call(list, "AlphaOfObject", Get(button, "pos"), Get(button, "size")) is 1f);
        if (selection == null && Get(list, "MaxDownScroll") is > 0f)
            selection = Get(list, "scrollSlider");
        if (selection != null) Set(menu, "selectedObject", selection);
    }
}
