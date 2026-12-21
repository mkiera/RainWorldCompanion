using UnityEngine;

namespace RWCompanion.Mod;

internal sealed class TitleScreenLabel
{
    private readonly List<object> _labels = new();
    private object? _menu;
    private string _key = "";

    internal void Update(object? loop, string version, int patches)
    {
        if (loop?.GetType().FullName != "Menu.MainMenu")
        {
            _menu = null;
            _labels.Clear();
            _key = "";
            return;
        }
        string key = version + "|" + patches;
        if (ReferenceEquals(loop, _menu) && key == _key) return;
        if (ReferenceEquals(loop, _menu)) foreach (var old in _labels) GameAccess.Call(old, "RemoveFromContainer");
        _labels.Clear();
        _menu = loop;
        _key = key;
        var container = GameAccess.Get(loop, "container")!;
        Add(container, "RWCompanion Hook " + version, 28.01f, 0.42f);
        Add(container, patches + (patches == 1 ? " patch loaded" : " patches loaded"), 13.01f, 0.28f);
    }

    private void Add(object container, string text, float y, float alpha)
    {
        var font = GameAccess.Call(GameAccess.FindType("RWCustom.Custom")!, "GetFont");
        var label = Activator.CreateInstance(GameAccess.FindType("FLabel")!, font, text);
        GameAccess.Set(label, "alignment", Enum.Parse(GameAccess.FindType("FLabelAlignment")!, "Left"));
        // The game draws menu text 0.01 off whole pixels to keep it sharp.
        GameAccess.Set(label, "x", 13.01f);
        GameAccess.Set(label, "y", y);
        GameAccess.Set(label, "alpha", alpha);
        GameAccess.Call(container, "AddChild", label);
        _labels.Add(label);
    }
}
