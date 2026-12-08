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
    public void The_game_hook_reads_the_switch_companion_saved()
    {
        using var live = new TempDirectory("live");
        using var install = new TempDirectory("install");
        string exe = CompanionExe(install);

        GameAutostart.Write(live.Path, enabled: true, exe);
        Assert.Equal(exe, CompanionAutostart.ExeToStart(live.Path, () => false));

        GameAutostart.Write(live.Path, enabled: false, exe);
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
}
