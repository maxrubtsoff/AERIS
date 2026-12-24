using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace Aeris.Speech;

internal sealed record SpeechSetupState(
    bool HasPython,
    bool HasWhisperTurbo,
    bool HasWhisperSmall,
    bool HasSpeakerModel,
    bool HasStopModel,
    bool HasNvidiaGpu,
    string PythonPath,
    string HfCacheDir,
    string RecognizerMode)
{
    internal bool HasRequiredWhisper => RecognizerMode switch
    {
        "cuda" => HasWhisperTurbo,
        "cpu" => HasWhisperSmall,
        _ => HasWhisperTurbo || HasWhisperSmall
    };

    internal bool Ready => HasPython && HasRequiredWhisper && HasSpeakerModel;

    internal string EstimatedDownloadText(bool useGpu)
    {
        var mb = 0;
        if (!HasPython) mb += 260;
        if (useGpu && HasNvidiaGpu)
        {
            if (!HasPython) mb += 520; // nvidia-cublas-cu12 + nvidia-cudnn-cu12
            if (!HasWhisperTurbo) mb += 1550;
        }
        else if (!HasWhisperSmall)
        {
            mb += 480;
        }
        if (!HasSpeakerModel) mb += 26;
        if (!HasStopModel) mb += 220;
        if (mb <= 0) return "Всё уже установлено";
        return mb >= 1000 ? $"~{mb / 1000.0:0.0} ГБ" : $"~{mb} МБ";
    }
}

internal sealed record SpeechSetupProgress(double Percent, string Stage, string Detail = "");

internal static class SpeechSetup
{
    internal const string WhisperTurboRepo = "mobiuslabsgmbh/faster-whisper-large-v3-turbo";
    internal const string WhisperSmallRepo = "Systran/faster-whisper-small";
    internal const string WhisperTurboCacheDir = "models--mobiuslabsgmbh--faster-whisper-large-v3-turbo";
    internal const string WhisperSmallCacheDir = "models--Systran--faster-whisper-small";

    const string UvZipUrl = "https://github.com/astral-sh/uv/releases/latest/download/uv-x86_64-pc-windows-msvc.zip";

    const string SpeakerModelUrl = "https://github.com/k2-fsa/sherpa-onnx/releases/download/speaker-recongition-models/wespeaker_en_voxceleb_resnet34_LM.onnx";
    const string SpeakerModelSha256 = "ce2c5db3fb2c438f1d58de35577c951bc27ea0d41ef74968de4a480a1a59e39b";

    const string GigaAmBaseUrl = "https://huggingface.co/ai-babai/gigaam-v4-onnx/resolve/d39e2a200f596315acef7003d246b65a73e9a327/ctc-e2e";
    const string GigaAmTokensSha256 = "c6a37fab667d53c37e66835c90083808daa116c3993c5e93ce518b5a3896de6e";
    const string GigaAmModelSha256 = "0f61ec8ca69517cb68e24531c5000053b80ab84cf7071cc294571edfae493462";

    internal static bool DetectNvidiaGpu() =>
        File.Exists(Path.Combine(Environment.SystemDirectory, "nvcuda.dll"));

    internal static string DefaultHfCacheDir()
    {
        var env = Environment.GetEnvironmentVariable("HF_HUB_CACHE");
        if (!string.IsNullOrWhiteSpace(env)) return env;
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".cache", "huggingface", "hub");
    }

    internal static string DefaultPythonPath(string home) =>
        Environment.GetEnvironmentVariable("AERIS_SPEECH_PYTHON")
        ?? Path.Combine(home, "tools", "speech", "Scripts", "python.exe");

    internal static bool HasWhisperSnapshot(string hfCacheDir, string modelCacheDir)
    {
        var snapshots = Path.Combine(hfCacheDir, modelCacheDir, "snapshots");
        if (!Directory.Exists(snapshots)) return false;
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(snapshots))
            {
                if (File.Exists(Path.Combine(dir, "model.bin"))) return true;
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return false;
    }

    internal static SpeechSetupState Inspect(
        string? recognizerMode = null,
        string? home = null,
        string? hfCacheDir = null,
        bool? hasNvidiaGpu = null)
    {
        var root = home ?? OptionsFile.Home;
        var cache = hfCacheDir ?? DefaultHfCacheDir();
        var python = home == null
            ? DefaultPythonPath(root)
            : Path.Combine(root, "tools", "speech", "Scripts", "python.exe");
        var speaker = Path.Combine(root, "tools", "speaker", "wespeaker_en_voxceleb_resnet34_LM.onnx");
        var stopDir = Path.Combine(root, "tools", "gigaam-v4");
        var hasStop = File.Exists(Path.Combine(stopDir, "model.int8.onnx"))
            && File.Exists(Path.Combine(stopDir, "tokens.txt"));

        return new SpeechSetupState(
            HasPython: File.Exists(python),
            HasWhisperTurbo: HasWhisperSnapshot(cache, WhisperTurboCacheDir),
            HasWhisperSmall: HasWhisperSnapshot(cache, WhisperSmallCacheDir),
            HasSpeakerModel: File.Exists(speaker),
            HasStopModel: hasStop,
            HasNvidiaGpu: hasNvidiaGpu ?? DetectNvidiaGpu(),
            PythonPath: python,
            HfCacheDir: cache,
            RecognizerMode: string.IsNullOrWhiteSpace(recognizerMode) ? "auto" : recognizerMode);
    }

    internal static async Task InstallAsync(
        bool useGpu,
        IProgress<SpeechSetupProgress> progress,
        CancellationToken ct,
        string? home = null)
    {
        var root = home ?? OptionsFile.Home;
        var toolsDir = Path.Combine(root, "tools");
        var speechDir = Path.Combine(toolsDir, "speech");
        var pythonExe = Path.Combine(speechDir, "Scripts", "python.exe");
        var gpu = useGpu && DetectNvidiaGpu();
        Directory.CreateDirectory(toolsDir);

        using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("AERIS-Setup/1.0");

        // 1. Ensure uv package manager is available.
        progress.Report(new(5, "Подготовка установщика…", "Проверяю uv"));
        var uv = await EnsureUvAsync(http, toolsDir, progress, ct);

        // 2. Create isolated Python 3.12 virtual environment.
        if (!File.Exists(pythonExe))
        {
            progress.Report(new(16, "Создаю изолированное окружение Python 3.12…", "Python в систему не устанавливается"));
            await RunProcessAsync(uv, ["venv", "--python", "3.12", speechDir], toolsDir, null, line =>
                progress.Report(new(22, "Создаю изолированное окружение Python 3.12…", TrimLine(line))), ct);
        }

        if (!File.Exists(pythonExe))
            throw new IOException("Не удалось создать окружение Python для речи.");

        // 3. Install speech Python dependencies (and NVIDIA CUDA runtime wheels if GPU mode).
        progress.Report(new(30, gpu
            ? "Устанавливаю faster-whisper и ускорение NVIDIA CUDA…"
            : "Устанавливаю faster-whisper и модули звука…", "Это займёт 1–3 минуты"));

        var pipArgs = new List<string>
        {
            "pip", "install",
            "--python", pythonExe,
            "--index-url", "https://pypi.org/simple",
            "faster-whisper", "sounddevice", "scipy", "sherpa-onnx==2.0.4"
        };
        if (gpu)
        {
            pipArgs.Add("nvidia-cublas-cu12");
            pipArgs.Add("nvidia-cudnn-cu12");
        }
        await RunProcessAsync(uv, pipArgs, toolsDir, null, line =>
            progress.Report(new(44, "Устанавливаю библиотеки распознавания речи…", TrimLine(line))), ct);

        // 4. Download offline Whisper model into Hugging Face hub cache.
        var repo = gpu ? WhisperTurboRepo : WhisperSmallRepo;
        var cacheDirName = gpu ? WhisperTurboCacheDir : WhisperSmallCacheDir;
        var hfCache = DefaultHfCacheDir();
        if (!HasWhisperSnapshot(hfCache, cacheDirName))
        {
            var label = gpu ? "Whisper Large-v3 Turbo (GPU)" : "Whisper Small (CPU)";
            progress.Report(new(56, $"Скачиваю модель {label}…", "Офлайн-веса сохраняются локально"));
            var script =
                "import os, sys\n" +
                "os.environ['HF_HUB_OFFLINE'] = '0'\n" +
                "from huggingface_hub import snapshot_download\n" +
                "path = snapshot_download(repo_id=sys.argv[1])\n" +
                "print('MODEL_OK', path, flush=True)\n";
            var env = new Dictionary<string, string>
            {
                ["HF_HUB_OFFLINE"] = "0",
                ["HF_HUB_DISABLE_TELEMETRY"] = "1"
            };
            await RunProcessAsync(pythonExe, ["-I", "-B", "-u", "-c", script, repo], toolsDir, env, line =>
                progress.Report(new(72, $"Скачиваю модель {label}…", TrimLine(line))), ct);
        }

        if (!HasWhisperSnapshot(hfCache, cacheDirName))
            throw new IOException($"Модель Whisper ({repo}) не найдена после загрузки.");

        // 5. Download speaker embedding model (wespeaker) and fast stop model (gigaam-v4) with SHA-256 verification.
        var speakerDir = Path.Combine(toolsDir, "speaker");
        Directory.CreateDirectory(speakerDir);
        await DownloadVerifiedAsync(
            http,
            SpeakerModelUrl,
            Path.Combine(speakerDir, "wespeaker_en_voxceleb_resnet34_LM.onnx"),
            SpeakerModelSha256,
            "Скачиваю модуль голоса…",
            84, 89, progress, ct);

        var stopDir = Path.Combine(toolsDir, "gigaam-v4");
        Directory.CreateDirectory(stopDir);
        await DownloadVerifiedAsync(
            http,
            $"{GigaAmBaseUrl}/tokens.txt",
            Path.Combine(stopDir, "tokens.txt"),
            GigaAmTokensSha256,
            "Скачиваю словарь быстрой команды «Стоп»…",
            89, 90, progress, ct);

        await DownloadVerifiedAsync(
            http,
            $"{GigaAmBaseUrl}/model.int8.onnx",
            Path.Combine(stopDir, "model.int8.onnx"),
            GigaAmModelSha256,
            "Скачиваю модель быстрой команды «Стоп»…",
            90, 96, progress, ct);

        // 6. Final smoke verification of imports.
        progress.Report(new(97, "Проверяю установленный движок…", "Импорт faster-whisper, sounddevice, sherpa-onnx"));
        await RunProcessAsync(
            pythonExe,
            ["-I", "-B", "-c", "import faster_whisper, sounddevice, scipy, sherpa_onnx; print('OK')"],
            toolsDir, null, null, ct);

        progress.Report(new(100, "Готово! Голосовой движок Whisper установлен.", ""));
    }

    static async Task<string> EnsureUvAsync(
        HttpClient http,
        string toolsDir,
        IProgress<SpeechSetupProgress> progress,
        CancellationToken ct)
    {
        var localUv = Path.Combine(toolsDir, "uv", "uv.exe");
        if (File.Exists(localUv)) return localUv;

        // Check existing uv in PATH or user profile.
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var entry in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(entry.Trim(), "uv.exe");
                if (File.Exists(candidate)) return candidate;
            }
            catch (ArgumentException) { }
        }
        var userUv = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".local", "bin", "uv.exe");
        if (File.Exists(userUv)) return userUv;

        // Download portable uv binary archive from official GitHub release.
        var uvDir = Path.Combine(toolsDir, "uv");
        Directory.CreateDirectory(uvDir);
        var zipPath = Path.Combine(uvDir, $"uv-{Guid.NewGuid():N}.zip");
        try
        {
            await DownloadFileAsync(http, UvZipUrl, zipPath, "Скачиваю установщик пакетов uv…", 6, 14, progress, ct);
            using var archive = ZipFile.OpenRead(zipPath);
            var entry = archive.Entries.FirstOrDefault(e =>
                e.Name.Equals("uv.exe", StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidDataException("В архиве uv не найден uv.exe.");
            var part = $"{localUv}.{Guid.NewGuid():N}.partial";
            try
            {
                entry.ExtractToFile(part, overwrite: true);
                File.Move(part, localUv, overwrite: true);
            }
            finally
            {
                TryDelete(part);
            }
        }
        finally
        {
            TryDelete(zipPath);
        }
        return localUv;
    }

    static async Task DownloadVerifiedAsync(
        HttpClient http,
        string url,
        string destination,
        string expectedSha256,
        string stage,
        double startPct,
        double endPct,
        IProgress<SpeechSetupProgress> progress,
        CancellationToken ct)
    {
        if (File.Exists(destination) && await CheckSha256Async(destination, expectedSha256, ct))
            return;

        var part = $"{destination}.{Guid.NewGuid():N}.partial";
        try
        {
            await DownloadFileAsync(http, url, part, stage, startPct, endPct, progress, ct);
            if (!await CheckSha256Async(part, expectedSha256, ct))
                throw new InvalidDataException($"Не совпала контрольная сумма файла {Path.GetFileName(destination)}.");
            File.Move(part, destination, overwrite: true);
        }
        finally
        {
            TryDelete(part);
        }
    }

    static async Task DownloadFileAsync(
        HttpClient http,
        string url,
        string destination,
        string stage,
        double startPct,
        double endPct,
        IProgress<SpeechSetupProgress> progress,
        CancellationToken ct)
    {
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        var total = response.Content.Headers.ContentLength;
        await using var input = await response.Content.ReadAsStreamAsync(ct);
        await using var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);
        var buffer = new byte[81920];
        long readTotal = 0;
        var lastReport = Environment.TickCount64;
        while (true)
        {
            var read = await input.ReadAsync(buffer, ct);
            if (read == 0) break;
            await output.WriteAsync(buffer.AsMemory(0, read), ct);
            readTotal += read;
            var now = Environment.TickCount64;
            if (now - lastReport >= 150)
            {
                lastReport = now;
                var pct = total > 0
                    ? startPct + (endPct - startPct) * Math.Clamp((double)readTotal / total.Value, 0, 1)
                    : startPct;
                var detail = total > 0
                    ? $"{readTotal / 1048576.0:0.0} / {total.Value / 1048576.0:0.0} МБ"
                    : $"{readTotal / 1048576.0:0.0} МБ";
                progress.Report(new(pct, stage, detail));
            }
        }
        progress.Report(new(endPct, stage, ""));
    }

    internal static async Task<bool> CheckSha256Async(string filePath, string expectedHex, CancellationToken ct)
    {
        await using var stream = File.OpenRead(filePath);
        var hash = await SHA256.HashDataAsync(stream, ct);
        return Convert.ToHexString(hash).Equals(expectedHex, StringComparison.OrdinalIgnoreCase);
    }

    static async Task RunProcessAsync(
        string fileName,
        IEnumerable<string> args,
        string workingDirectory,
        Dictionary<string, string>? envOverrides,
        Action<string>? onOutput,
        CancellationToken ct)
    {
        var psi = new ProcessStartInfo(fileName)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = workingDirectory
        };
        foreach (var arg in args) psi.ArgumentList.Add(arg);
        if (envOverrides != null)
        {
            foreach (var (k, v) in envOverrides) psi.Environment[k] = v;
        }

        using var process = Process.Start(psi) ?? throw new IOException($"Не удалось запустить {Path.GetFileName(fileName)}.");
        var tail = new Queue<string>(8);
        void Record(string? line)
        {
            if (string.IsNullOrWhiteSpace(line)) return;
            lock (tail)
            {
                if (tail.Count == 8) tail.Dequeue();
                tail.Enqueue(line);
            }
            onOutput?.Invoke(line);
        }

        var readOut = Task.Run(async () =>
        {
            while (await process.StandardOutput.ReadLineAsync(ct) is { } line) Record(line);
        }, ct);
        var readErr = Task.Run(async () =>
        {
            while (await process.StandardError.ReadLineAsync(ct) is { } line) Record(line);
        }, ct);

        using var reg = ct.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch { }
        });

        await process.WaitForExitAsync(ct);
        try { await Task.WhenAll(readOut, readErr); } catch (OperationCanceledException) { }

        if (process.ExitCode != 0)
        {
            string summary;
            lock (tail) { summary = tail.LastOrDefault() ?? $"код {process.ExitCode}"; }
            throw new IOException($"Ошибка этапа ({Path.GetFileName(fileName)}): {TrimLine(summary)}");
        }
    }

    static string TrimLine(string line)
    {
        var trimmed = line.Trim();
        return trimmed.Length > 92 ? trimmed[..89] + "…" : trimmed;
    }

    static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
