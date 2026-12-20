using System.Runtime.CompilerServices;

namespace RWCompanion.Patches.RainMeadow;

internal sealed class PendingEnding
{
    internal sealed class Signal(object sender, object lobby, object save, uint generation, int tick)
    {
        internal bool Matches(object peer, object current, object state, uint epoch, int now, int limit) =>
            ReferenceEquals(sender, peer) && ReferenceEquals(lobby, current) && ReferenceEquals(save, state) &&
            epoch == generation && unchecked((uint)(now - tick)) <= limit;
    }

    private readonly ConditionalWeakTable<object, Signal> signals = new();

    internal void Start(object game, object sender, object lobby, object save, uint generation, int tick) =>
        signals.Add(game, new Signal(sender, lobby, save, generation, tick));

    internal Signal? Take(object game)
    {
        if (!signals.TryGetValue(game, out var signal)) return null;
        signals.Remove(game);
        return signal;
    }
}
