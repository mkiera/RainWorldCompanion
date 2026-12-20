namespace RWCompanion.Patches.RainMeadow;

internal static class OnlineSlotWriter
{
    internal static void Write(string directory, string name, byte[] data, bool readFailed)
    {
        if (data == null || data.Length == 0) throw new InvalidDataException("Cannot write an empty Meadow slot.");
        var path = Path.Combine(directory, name);
        bool replace = File.Exists(path);
        if (replace && readFailed)
            throw new IOException($"Cannot overwrite {name} after a failed read.");

        Directory.CreateDirectory(directory);
        var pending = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var stream = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        bool replacing = false;
        try
        {
            using (stream)
            {
                stream.Write(data, 0, data.Length);
                stream.Flush(true);
            }
            if (replace)
            {
                var backups = Directory.CreateDirectory(Path.Combine(directory, "rwcompanion-backups"));
                replacing = true;
                File.Replace(pending, path, Path.Combine(backups.FullName, name));
            }
            else File.Move(pending, path);
        }
        catch
        {
            try
            {
                // Windows can remove the destination before a replacement fails.
                if (replacing && !File.Exists(path)) File.Move(pending, path);
                else File.Delete(pending);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }
}
