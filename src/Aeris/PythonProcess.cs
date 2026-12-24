using System.Diagnostics;
using System.Text;

namespace Aeris;

// Both local workers have private pipes and a separate lifetime. Neither
// needs a shell, a visible console, a script from the CWD or the Python user site.
internal static class PythonProcess
{
    internal static Process Start(string script)
    {
        var python = Environment.GetEnvironmentVariable("AERIS_SPEECH_PYTHON") ??
            Path.Combine(OptionsFile.Home, "tools", "speech", "Scripts", "python.exe");
        if (!File.Exists(python) || !File.Exists(script)) throw new FileNotFoundException();
        var info = new ProcessStartInfo(python)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8,
            WorkingDirectory = Path.GetDirectoryName(script)!
        };
        info.ArgumentList.Add("-I");
        info.ArgumentList.Add("-B");
        info.ArgumentList.Add("-u");
        info.ArgumentList.Add(script);
        return Process.Start(info) ?? throw new IOException();
    }
}
