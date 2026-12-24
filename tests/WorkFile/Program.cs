using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace WorkFile;

// A local, external file tool for two unrelated acceptance tests. It can only
// operate on fresh test copies under artifacts/night, never on a registered base.
internal static class Program
{
    static async Task<int> Main()
    {
        Console.InputEncoding = Console.OutputEncoding = new UTF8Encoding(false);
        if (Environment.GetEnvironmentVariable("AERIS_TOOL_SENTINEL") != null) return 1;
        var root = Environment.CurrentDirectory;
        string night = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../night"));
        if (!Path.GetFullPath(root).StartsWith(night + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
            !Regex.IsMatch(Path.GetFileName(root), @"^\.aeris-[a-f0-9]{32}\.work\z")) return 2;
        using var request = JsonDocument.Parse(Console.ReadLine() ?? "{}");
        var data = request.RootElement;
        string? copy = data.GetProperty("copy").GetString();
        string? input = data.GetProperty("input").GetString();
        string? phase = data.GetProperty("phase").GetString();
        if (data.GetProperty("protocol").GetInt32() != 1 || phase is not ("apply" or "verify") || copy == null ||
            Path.GetDirectoryName(Path.GetFullPath(copy)) != Path.Combine(root, "target") ||
            input != null && Path.GetDirectoryName(Path.GetFullPath(input)) != root) return 2;

        string summary;
        bool valid = true;
        if (Path.GetFileName(copy) == Designer.DatabaseName)
        {
            var training = Directory.GetParent(root)!;
            var stand = training.Parent!;
            if (stand.Parent?.FullName != Path.Combine(night, "1c") || !Regex.IsMatch(stand.Name, "^stand-[a-f0-9]{32}$") ||
                training.Name != "training") return 3;
            string platform = File.ReadAllText(Path.Combine(stand.FullName, "platform.txt"));
            var exe = Designer.Exe(platform);
            string database = Path.GetDirectoryName(copy)!;
            if (phase == "apply")
            {
                string[] command = Path.GetExtension(input) switch
                {
                    ".cf" => ["/LoadCfg", input!, "/UpdateDBCfg"],
                    ".dt" => ["/RestoreIB", input!],
                    null => ["/UpdateDBCfg"],
                    _ => throw new InvalidDataException()
                };
                await Designer.Run(exe, database, root, "применение", command, default);
                summary = "Готово";
            }
            else
            {
                var check = Directory.CreateDirectory(Path.Combine(root, "verification")).FullName;
                // Opening a database for export may change its service records.
                // The protocol requires the verified candidate to stay byte-identical.
                var scratch = Directory.CreateDirectory(Path.Combine(root, "scratch")).FullName;
                File.Copy(copy, Path.Combine(scratch, Designer.DatabaseName));
                await Designer.Run(exe, scratch, root, "проверка", ["/DumpConfigToFiles", check], default);
                summary = Designer.VersionFrom(Path.Combine(check, "Configuration.xml"));
            }
        }
        else
        {
            var folder = Directory.GetParent(root)!;
            if (folder.Parent?.FullName != Path.Combine(night, "windows") ||
                !Regex.IsMatch(folder.Name, "^transform-[a-f0-9]{32}$") || input != null ||
                Path.GetFileName(copy) != "notes.txt") return 4;
            string text = File.ReadAllText(copy);
            if (phase == "apply")
            {
                if (text == "wait") await Task.Delay(TimeSpan.FromMinutes(1));
                if (text != "unchanged") File.WriteAllText(copy, text.ToUpperInvariant());
            }
            else
            {
                if (text == "WRONG") valid = false;
                if (text == "CHANGED") File.AppendAllText(copy, "...");
                if (text != text.ToUpperInvariant()) return 5;
            }
            summary = "Верхний регистр";
        }
        string digest = valid ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(copy))) : new string('0', 64);
        Console.WriteLine(JsonSerializer.Serialize(new { Ok = true, Digest = digest, Summary = summary }));
        return 0;
    }
}
