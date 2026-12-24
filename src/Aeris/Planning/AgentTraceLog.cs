using System.Text;
using Aeris.Core;

namespace Aeris;

internal static class AgentTraceLog
{
    const long MaxBytes = 2 * 1024 * 1024;
    static readonly Lock gate = new();

    internal static string FilePath => Path.Combine(OptionsFile.Home, "agent-trace.log");

    internal static void Write(bool isolated, string line)
    {
        if (isolated) return;
        try
        {
            var clean = Privacy.CleanPreservingUrls(line);
            lock (gate)
            {
                var path = FilePath;
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                if (File.Exists(path) && new FileInfo(path).Length > MaxBytes)
                {
                    var prev = Path.Combine(OptionsFile.Home, "agent-trace.prev.log");
                    File.Move(path, prev, overwrite: true);
                }
                File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {clean}\n", Encoding.UTF8);
            }
        }
        catch { }
    }
}
