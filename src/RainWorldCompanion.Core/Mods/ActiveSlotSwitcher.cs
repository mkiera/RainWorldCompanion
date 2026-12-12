// RainWorldCompanion.Core.System exists in this assembly, so a using written inside the namespace
// body would bind "System" to that namespace instead of the BCL root.
using RainWorldCompanion.Core.Backups;
using RainWorldCompanion.Core.Saves;
using RainWorldCompanion.Core.System;

namespace RainWorldCompanion.Core.Mods;

public sealed record ActiveSlotResult(bool Changed, string? Problem)
{
    public static ActiveSlotResult Refused(string problem) => new(false, problem);

    public static readonly ActiveSlotResult Unchanged = new(false, null);
}

/// <summary>
/// Picks which save slot Rain World opens, by rewriting the SaveSlot record in the options file.
/// The game writes that file when it closes, so this refuses while it runs: a change made then
/// would be overwritten by the slot the game still had open.
/// </summary>
public sealed class ActiveSlotSwitcher
{
    /// <summary>The slots the game's own options menu offers: sav, sav2 and sav3.</summary>
    public const int SlotCount = 3;

    private readonly string _saveRoot;
    private readonly IGameProcessDetector _gameDetector;
    private readonly BackupService? _backups;

    public ActiveSlotSwitcher(string saveRoot, IGameProcessDetector gameDetector, BackupService? backups = null)
    {
        _saveRoot = saveRoot ?? throw new ArgumentNullException(nameof(saveRoot));
        _gameDetector = gameDetector ?? throw new ArgumentNullException(nameof(gameDetector));
        _backups = backups;
    }

    /// <param name="slot">Zero-based, as the game stores it: 0 is sav.</param>
    public ActiveSlotResult Switch(int slot)
    {
        if (_gameDetector.IsGameRunning(out string? processName))
        {
            return ActiveSlotResult.Refused(Running(processName));
        }

        string optionsPath = Path.Combine(_saveRoot, OptionsFile.FileName);
        if (!File.Exists(optionsPath))
        {
            return ActiveSlotResult.Refused("The save folder holds no options file, so the active slot cannot be changed. Start Rain World once first.");
        }

        OptionsRead before = OptionsFile.ReadFile(optionsPath);
        if (!before.Read)
        {
            return ActiveSlotResult.Refused(before.Problem ?? "The options file could not be read.");
        }

        if (before.SaveSlot == slot)
        {
            return ActiveSlotResult.Unchanged;
        }

        byte[] original;
        byte[] rewritten;
        try
        {
            original = File.ReadAllBytes(optionsPath);
            rewritten = OptionsWriter.SetSaveSlot(original, slot);
        }
        catch (Exception ex) when (ex is SaveContainerException or IOException or UnauthorizedAccessException)
        {
            return ActiveSlotResult.Refused($"The options file could not be prepared ({ex.Message}), so nothing was changed.");
        }

        string staged = optionsPath + "." + Guid.NewGuid().ToString("N") + ".rwc-tmp";
        try
        {
            File.WriteAllBytes(staged, rewritten);

            // The staged copy must read back as the same settings with only the slot changed,
            // or it does not replace the file the game reads.
            OptionsRead after = OptionsFile.ReadFile(staged);
            if (!after.Read || after.SaveSlot != slot
                || !after.EnabledModIds.SequenceEqual(before.EnabledModIds, StringComparer.Ordinal)
                || !SameOrder(after.LoadOrder, before.LoadOrder))
            {
                return ActiveSlotResult.Refused("The rewritten options file did not read back as expected, so nothing was changed.");
            }

            using IDisposable? lease = _backups?.AcquireOperationLock();

            if (_gameDetector.IsGameRunning(out processName))
            {
                return ActiveSlotResult.Refused(Running(processName));
            }

            if (!File.ReadAllBytes(optionsPath).AsSpan().SequenceEqual(original))
            {
                return ActiveSlotResult.Refused("The options file changed while the switch was being prepared. Refresh and try again.");
            }

            File.Move(staged, optionsPath, overwrite: true);
            return new ActiveSlotResult(true, null);
        }
        catch (BackupBusyException ex)
        {
            return ActiveSlotResult.Refused(ex.Message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ActiveSlotResult.Refused($"The options file could not be written ({ex.Message}).");
        }
        finally
        {
            try
            {
                File.Delete(staged);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A leftover staging file is harmless: the game reads only "options".
            }
        }
    }

    private static string Running(string? processName) =>
        $"Rain World is running (process \"{processName ?? "RainWorld"}\"). Close the game before changing the active slot.";

    private static bool SameOrder(IReadOnlyDictionary<string, int> a, IReadOnlyDictionary<string, int> b) =>
        a.Count == b.Count && a.All(pair => b.TryGetValue(pair.Key, out int value) && value == pair.Value);
}
