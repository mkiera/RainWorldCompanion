using RainWorldCompanion.Core.Live;
using RainWorldCompanion.LiveProtocol;
using RWCompanion.Mod;

namespace RainWorldCompanion.Tests;

public sealed class GameAutostartTests
{
    private static string CompanionExe(TempDirectory directory)
    {
        string exe = directory.Resolve(ProtocolInfo.CompanionExeName);
        File.WriteAllBytes(exe, [0]);
        return exe;
    }

    [Fact]
    public void The_game_hook_starts_the_copy_companion_wrote_when_the_switch_is_on()
    {
        using var live = new TempDirectory("live");
        using var install = new TempDirectory("install");
        string exe = CompanionExe(install);

        Assert.True(GameAutostart.Write(live.Path, enabled: true, exe));

        Assert.Equal(exe, CompanionAutostart.ExeToStart(live.Path, () => false));
    }

    [Fact]
    public void The_game_hook_starts_nothing_when_the_switch_is_off()
    {
        using var live = new TempDirectory("live");
        using var install = new TempDirectory("install");
        GameAutostart.Write(live.Path, enabled: false, CompanionExe(install));

        Assert.Null(CompanionAutostart.ExeToStart(live.Path, () => false));
    }

    [Fact]
    public void The_game_hook_starts_nothing_when_companion_is_already_open()
    {
        using var live = new TempDirectory("live");
        using var install = new TempDirectory("install");
        GameAutostart.Write(live.Path, enabled: true, CompanionExe(install));

        Assert.Null(CompanionAutostart.ExeToStart(live.Path, () => true));
    }

    [Fact]
    public void The_game_hook_starts_nothing_when_companion_never_ran_or_was_removed()
    {
        using var live = new TempDirectory("live");
        using var install = new TempDirectory("install");
        Assert.Null(CompanionAutostart.ExeToStart(live.Path, () => false));

        string exe = CompanionExe(install);
        GameAutostart.Write(live.Path, enabled: true, exe);
        File.Delete(exe);

        Assert.Null(CompanionAutostart.ExeToStart(live.Path, () => false));
    }

    [Theory]
    [InlineData("cmd.exe")]
    [InlineData("RainWorldCompanion.exe.bat")]
    public void Only_companion_itself_is_ever_started(string name)
    {
        using var live = new TempDirectory("live");
        using var install = new TempDirectory("install");
        string other = install.Resolve(name);
        File.WriteAllBytes(other, [0]);

        // A process that is not Companion, such as a test host, writes nothing.
        Assert.False(GameAutostart.Write(live.Path, enabled: true, other));
        Assert.False(File.Exists(live.Resolve(ProtocolInfo.AutostartFileName)));

        // A file edited by hand to point somewhere else is refused by the Game Hook.
        File.WriteAllText(live.Resolve(ProtocolInfo.AutostartFileName), LiveJson.Serialize(new LiveAutostart { Enabled = true, ExePath = other }));
        Assert.Null(CompanionAutostart.ExeToStart(live.Path, () => false));
    }

    [Fact]
    public void A_fresh_note_from_the_game_hook_is_read_once()
    {
        using var live = new TempDirectory("live");
        DateTime now = DateTime.UtcNow;
        File.WriteAllText(live.Resolve(ProtocolInfo.StartedByGameFileName), now.AddSeconds(-5).Ticks.ToString());

        Assert.True(GameAutostart.ConsumeStartedByGame(live.Path, now));
        Assert.False(GameAutostart.ConsumeStartedByGame(live.Path, now));
    }

    [Fact]
    public void An_old_note_does_not_hide_a_copy_the_user_opened()
    {
        using var live = new TempDirectory("live");
        DateTime now = DateTime.UtcNow;
        File.WriteAllText(live.Resolve(ProtocolInfo.StartedByGameFileName), now.AddHours(-1).Ticks.ToString());

        Assert.False(GameAutostart.ConsumeStartedByGame(live.Path, now));
        Assert.False(File.Exists(live.Resolve(ProtocolInfo.StartedByGameFileName)));
    }
}
