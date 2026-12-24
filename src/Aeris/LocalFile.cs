namespace Aeris;

// Write once, retry only the same-directory rename if another handle temporarily denies replacement.
internal static class LocalFile
{
    internal static void Save(string path, ReadOnlySpan<byte> data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".new";
        bool created = false;
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                stream.Write(data);
                stream.Flush(true);
            }
            for (int attempt = 0; ; attempt++)
                try
                {
                    File.Move(temporary, path, true);
                    created = false;
                    return;
                }
                catch (Exception ex) when (attempt < 4 && ex is IOException or UnauthorizedAccessException &&
                    (ex.HResult & 0xffff) is 5 or 32 or 33)
                {
                    Thread.Sleep(10 << attempt);
                }
        }
        finally
        {
            if (created)
                try { File.Delete(temporary); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
