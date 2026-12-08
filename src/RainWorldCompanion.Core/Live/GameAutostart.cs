using RainWorldCompanion.LiveProtocol;

namespace RainWorldCompanion.Core.Live;

/// <summary>
/// The Game Hook starts Companion when Rain World starts. It reads the switch and Companion's path
/// from a file here, because Companion is not running to be asked.
/// </summary>
public static class GameAutostart
{
    // The Game Hook writes its note just before it starts Companion.
    private static readonly TimeSpan NoteLifetime = TimeSpan.FromMinutes(2);

    /// <summary>Writes nothing for a process that is not Companion itself, such as a test host.</summary>
    public static bool Write(string directory, bool enabled, string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath)
            || !string.Equals(Path.GetFileName(exePath), ProtocolInfo.CompanionExeName, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        Directory.CreateDirectory(directory);
        string temporary = Path.Combine(directory, "autostart." + Guid.NewGuid().ToString("N") + ".tmp");
        File.WriteAllText(temporary, LiveJson.Serialize(new LiveAutostart { Enabled = enabled, ExePath = Path.GetFullPath(exePath) }));
        File.Move(temporary, Path.Combine(directory, ProtocolInfo.AutostartFileName), true);
        return true;
    }

    /// <summary>True when the Game Hook started this copy a moment ago. The note is removed either way.</summary>
    public static bool ConsumeStartedByGame(string directory, DateTime utcNow)
    {
        string note = Path.Combine(directory, ProtocolInfo.StartedByGameFileName);
        try
        {
            if (!File.Exists(note))
            {
                return false;
            }

            string text = File.ReadAllText(note).Trim();
            File.Delete(note);
            return long.TryParse(text, out long ticks)
                && ticks > 0
                && ticks <= DateTime.MaxValue.Ticks
                && (utcNow - new DateTime(ticks, DateTimeKind.Utc)).Duration() <= NoteLifetime;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
