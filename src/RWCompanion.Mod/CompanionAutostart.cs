using System.Diagnostics;
using RainWorldCompanion.LiveProtocol;

namespace RWCompanion.Mod;

internal static class CompanionAutostart
{
    private static bool _tried;

    internal static void TryStart(Action<string> log)
    {
        if (_tried) return;
        _tried = true;
        try
        {
            string directory = ProtocolInfo.DiscoveryDirectory;
            if (ExeToStart(directory, IsCompanionRunning) is not { } exe) return;
            File.WriteAllText(Path.Combine(directory, ProtocolInfo.StartedByGameFileName), DateTime.UtcNow.Ticks.ToString());
            // Through Explorer, so Companion is not a child of the game: Steam counts the game as running while a child of it lives.
            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + exe + "\"") { UseShellExecute = false });
            log("Started RainWorld Companion.");
        }
        catch (Exception exception)
        {
            log("RainWorld Companion was not started: " + exception.GetBaseException().Message);
        }
    }

    internal static string? ExeToStart(string directory, Func<bool> isRunning)
    {
        string file = Path.Combine(directory, ProtocolInfo.AutostartFileName);
        if (!File.Exists(file)) return null;
        var settings = LiveJson.Deserialize<LiveAutostart>(File.ReadAllText(file));
        if (settings is not { Enabled: true } || string.IsNullOrWhiteSpace(settings.ExePath)) return null;
        // The file is user-writable, so only Companion itself is ever started from it.
        if (!Path.IsPathRooted(settings.ExePath) || settings.ExePath.IndexOf('"') >= 0
            || !string.Equals(Path.GetFileName(settings.ExePath), ProtocolInfo.CompanionExeName, StringComparison.OrdinalIgnoreCase)
            || !File.Exists(settings.ExePath))
            return null;
        return isRunning() ? null : settings.ExePath;
    }

    private static bool IsCompanionRunning()
    {
        try
        {
            using var mutex = Mutex.OpenExisting(ProtocolInfo.SingleInstanceMutexName);
            return true;
        }
        catch (WaitHandleCannotBeOpenedException) { return false; }
        // Held by a process this one may not open: it exists.
        catch (UnauthorizedAccessException) { return true; }
    }
}
