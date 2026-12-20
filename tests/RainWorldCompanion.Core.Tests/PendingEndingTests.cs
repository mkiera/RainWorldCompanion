using RWCompanion.Patches.RainMeadow;

namespace RainWorldCompanion.Tests;

public class PendingEndingTests
{
    [Fact]
    public void An_ending_message_can_only_confirm_one_win_in_the_same_game_and_save()
    {
        var pending = new PendingEnding();
        object game = new(), player = new(), lobby = new(), save = new();
        pending.Start(game, player, lobby, save, 2, 500);
        Assert.Null(pending.Take(new object()));
        var signal = pending.Take(game);
        Assert.NotNull(signal);
        Assert.Null(pending.Take(game));

        Assert.True(signal.Matches(player, lobby, save, 2, 620, 120));
        Assert.False(signal.Matches(new object(), lobby, save, 2, 620, 120));
        Assert.False(signal.Matches(player, new object(), save, 2, 620, 120));
        Assert.False(signal.Matches(player, lobby, new object(), 2, 620, 120));
        Assert.False(signal.Matches(player, lobby, save, 3, 620, 120));
        Assert.False(signal.Matches(player, lobby, save, 2, 621, 120));
        Assert.False(signal.Matches(player, lobby, save, 2, 499, 120));
    }
}
