using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Sequence.App.Models;

namespace Sequence.App.Services;

public sealed record SpeechModel(string Name, string File, long Bytes, string Sha256)
{
    public override string ToString() => $"{Name} ({Bytes / 1_000_000} MB)";
}

public sealed record SpokenWord(double Start, double End, string Text);

public sealed record SpeechStep(string Text, double Fraction = -1);

public sealed record SpeechLanguage(string Name, string Code)
{
    public override string ToString() => Name;
}

public static partial class Transcriber
{
    private static readonly string Folder = Path.Combine(Config.DataFolder, "Speech");
    private static readonly string Engine = Path.Combine(Folder, "bin", "whisper-cli.exe");
    private static readonly string Cache = Path.Combine(Folder, "Transcripts");
    private static readonly HttpClient Client = CreateClient();

    private static HttpClient CreateClient()
    {
        HttpClient Result = new() { Timeout = Timeout.InfiniteTimeSpan };
        Result.DefaultRequestHeaders.UserAgent.ParseAdd(Config.AppName);
        return Result;
    }

    private static string ModelPath(SpeechModel Model) => Path.Combine(Folder, "models", Model.File);

    private static string Staged => Path.Combine(Folder, "engine.zip");

    public static bool IsInstalled => File.Exists(Engine) || File.Exists(Staged);

    public static long InstalledBytes => Directory.Exists(Folder)
        ? new DirectoryInfo(Folder).EnumerateFiles("*", SearchOption.AllDirectories).Where(File => !File.FullName.StartsWith(Cache, StringComparison.OrdinalIgnoreCase)).Sum(File => File.Length)
        : 0;

    public static void Remove()
    {
        foreach (string Part in new[] { Path.GetDirectoryName(Engine)!, Path.Combine(Folder, "models") })
        {
            if (Directory.Exists(Part))
            {
                Directory.Delete(Part, true);
            }
        }

        File.Delete(Staged);
    }

    public static long MissingBytes(SpeechModel Model) => (IsInstalled ? 0 : Config.SpeechEngineBytes) + (File.Exists(ModelPath(Model)) ? 0 : Model.Bytes);

    public static async Task PrepareAsync(SpeechModel Model, IProgress<SpeechStep> Progress, CancellationToken Cancellation)
    {
        if (!File.Exists(Engine))
        {
            bool Ready = File.Exists(Staged) && Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Staged))).Equals(Config.SpeechEngineSha256, StringComparison.OrdinalIgnoreCase);
            if (!Ready)
            {
                File.Delete(Staged);
            }

            string Zip = Ready ? Staged : await DownloadAsync(Config.SpeechEngineUrl, Config.SpeechEngineSha256, Config.SpeechEngineBytes, "the speech engine", Progress, Cancellation);
            try
            {
                Progress.Report(new SpeechStep("Unpacking the speech engine…"));
                string Target = Path.GetDirectoryName(Engine)!;
                Directory.CreateDirectory(Target);
                using ZipArchive Archive = ZipFile.OpenRead(Zip);
                foreach (ZipArchiveEntry Entry in Archive.Entries.Where(Entry => Entry.Name is "whisper-cli.exe" or "whisper.dll" || Entry.Name.StartsWith("ggml", StringComparison.OrdinalIgnoreCase)))
                {
                    Entry.ExtractToFile(Path.Combine(Target, Entry.Name), true);
                }
            }
            finally
            {
                File.Delete(Zip);
            }
        }

        if (!File.Exists(ModelPath(Model)))
        {
            string Downloaded = await DownloadAsync(Config.SpeechModelUrl + Model.File, Model.Sha256, Model.Bytes, $"the {Model.Name.ToLowerInvariant()} speech model", Progress, Cancellation);
            Directory.CreateDirectory(Path.GetDirectoryName(ModelPath(Model))!);
            File.Move(Downloaded, ModelPath(Model), true);
        }
    }

    private static async Task<string> DownloadAsync(string Url, string Sha256, long Bytes, string What, IProgress<SpeechStep> Progress, CancellationToken Cancellation)
    {
        Directory.CreateDirectory(Folder);
        string Partial = Path.Combine(Folder, $"{Guid.NewGuid():N}.part");
        try
        {
            using HttpResponseMessage Response = await Client.GetAsync(Url, HttpCompletionOption.ResponseHeadersRead, Cancellation);
            Response.EnsureSuccessStatusCode();
            await using (Stream Source = await Response.Content.ReadAsStreamAsync(Cancellation))
            await using (FileStream Target = File.Create(Partial))
            {
                byte[] Buffer = new byte[1 << 16];
                long Done = 0;
                long Reported = 0;
                int Read;
                while ((Read = await Source.ReadAsync(Buffer, Cancellation)) > 0)
                {
                    await Target.WriteAsync(Buffer.AsMemory(0, Read), Cancellation);
                    Done += Read;
                    if (Done - Reported > Bytes / 100)
                    {
                        Reported = Done;
                        Progress.Report(new SpeechStep($"Downloading {What}… {Done * 100 / Math.Max(1, Bytes)}%", (double)Done / Math.Max(1, Bytes)));
                    }
                }
            }

            Progress.Report(new SpeechStep($"Checking {What}…"));
            await using (FileStream Check = File.OpenRead(Partial))
            {
                if (!Convert.ToHexString(await SHA256.HashDataAsync(Check, Cancellation)).Equals(Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException($"The download of {What} didn't match its checksum, so it wasn't used.");
                }
            }

            return Partial;
        }
        catch
        {
            File.Delete(Partial);
            throw;
        }
    }

    private static string CacheKey(MediaAsset Asset)
    {
        FileInfo Info = new(Asset.FilePath);
        string Identity = $"{Path.GetFullPath(Asset.FilePath).ToUpperInvariant()}|{(Info.Exists ? Info.Length : 0)}|{(Info.Exists ? Info.LastWriteTimeUtc.Ticks : 0)}";
        return Path.Combine(Cache, $"{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Identity)))[..32]}.json");
    }

    public static List<SpokenWord> Load(MediaAsset Asset)
    {
        try
        {
            string FilePath = CacheKey(Asset);
            return File.Exists(FilePath) ? JsonSerializer.Deserialize<List<SpokenWord>>(File.ReadAllText(FilePath)) ?? [] : [];
        }
        catch (Exception Error) when (Error is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    internal static void Save(MediaAsset Asset, List<SpokenWord> Words)
    {
        Directory.CreateDirectory(Cache);
        File.WriteAllText(CacheKey(Asset), JsonSerializer.Serialize(Words));
    }

    public static async Task<int> TranscribeAsync(MediaAsset Asset, double From, double To, SpeechModel Model, string Language, IProgress<SpeechStep> Progress, CancellationToken Cancellation, string? Label = null, bool English = false)
    {
        Label ??= Asset.Name;
        Progress.Report(new SpeechStep($"Reading the sound from {Label}…", 0));
        string Ffmpeg = FfmpegExportService.FindFfmpeg() ?? throw new FileNotFoundException("FFmpeg wasn't found, so the sound couldn't be read.");
        string Sound = Path.Combine(Path.GetTempPath(), $"SequenceSpeech-{Guid.NewGuid():N}.wav");
        string Output = Path.ChangeExtension(Sound, null);
        try
        {
            await RunAsync(Ffmpeg, ["-v", "error", "-y", "-ss", From.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture), "-to", To.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture),
                "-i", Asset.FilePath, "-vn", "-ar", "16000", "-ac", "1", "-c:a", "pcm_s16le", Sound], null, Cancellation);
            int Threads = Math.Max(1, Environment.ProcessorCount / 2);
            Progress.Report(new SpeechStep(English ? $"Listening to {Label} and translating it to English…" : $"Listening to {Label}…", 0));
            await RunAsync(Engine, ["-m", ModelPath(Model), "-f", Sound, "-l", Language, "-ml", "1", "-sow", "-oj", "-of", Output, "-t", Threads.ToString(System.Globalization.CultureInfo.InvariantCulture), "-pp", "-np", .. English ? ["-tr"] : Array.Empty<string>()],
                Line =>
                {
                    if (Percent().Match(Line) is { Success: true } Found)
                    {
                        Progress.Report(new SpeechStep($"Listening to {Label}… {Found.Groups[1].Value}%", int.Parse(Found.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) / 100.0));
                    }
                }, Cancellation);
            using JsonDocument Document = JsonDocument.Parse(await File.ReadAllTextAsync(Output + ".json", Cancellation));
            List<SpokenWord> Heard = [.. Document.RootElement.GetProperty("transcription").EnumerateArray()
                .Select(Item => new SpokenWord(From + Item.GetProperty("offsets").GetProperty("from").GetDouble() / 1000, From + Item.GetProperty("offsets").GetProperty("to").GetDouble() / 1000, Item.GetProperty("text").GetString()?.Trim() ?? ""))
                .Where(Word => Word.Text.Length > 0 && !Word.Text.StartsWith('['))];
            List<SpokenWord> Kept = [.. Load(Asset).Where(Word => Word.End <= From || Word.Start >= To), .. Heard];
            Save(Asset, [.. Kept.OrderBy(Word => Word.Start)]);
            return Heard.Count;
        }
        finally
        {
            File.Delete(Sound);
            File.Delete(Output + ".json");
        }
    }

    private static async Task RunAsync(string Program, IEnumerable<string> Arguments, Action<string>? Listen, CancellationToken Cancellation)
    {
        ProcessStartInfo Start = new(Program) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (string Argument in Arguments)
        {
            Start.ArgumentList.Add(Argument);
        }

        using Process Running = Process.Start(Start) ?? throw new InvalidOperationException($"{Path.GetFileName(Program)} didn't start.");
        try
        {
            Running.PriorityClass = ProcessPriorityClass.BelowNormal;
        }
        catch (InvalidOperationException)
        {
        }

        StringBuilder Errors = new();
        Running.ErrorDataReceived += (_, Event) =>
        {
            if (Event.Data is { } Line)
            {
                Listen?.Invoke(Line);
                Errors.AppendLine(Line);
            }
        };
        Running.OutputDataReceived += (_, _) => { };
        Running.BeginErrorReadLine();
        Running.BeginOutputReadLine();
        using CancellationTokenRegistration Stop = Cancellation.Register(() =>
        {
            try
            {
                Running.Kill(true);
            }
            catch (InvalidOperationException)
            {
            }
        });
        await Running.WaitForExitAsync(Cancellation);
        if (Running.ExitCode != 0)
        {
            throw new InvalidOperationException($"{Path.GetFileName(Program)} stopped: {Errors.ToString().Trim().Split('\n').LastOrDefault()}");
        }
    }

    [GeneratedRegex(@"progress\s*=\s*(\d+)%")]
    private static partial Regex Percent();

    public static List<Cue> Lines(IReadOnlyList<SpokenWord> Words)
    {
        List<Cue> Cues = [];
        List<SpokenWord> Line = [];
        foreach (SpokenWord Word in Words)
        {
            bool Break = Line.Count > 0 && (Word.Start - Line[^1].End > Config.CaptionPauseSeconds
                || string.Join(' ', Line.Select(Item => Item.Text)).Length + Word.Text.Length + 1 > Config.CaptionCharacters
                || Word.End - Line[0].Start > Config.CaptionLongestSeconds
                || ".?!".Contains(Line[^1].Text[^1]));
            if (Break)
            {
                Cues.Add(new Cue(Line[0].Start, Line[^1].End, string.Join(' ', Line.Select(Item => Item.Text)), [.. Line.Select(Item => Item.Start)]));
                Line.Clear();
            }

            Line.Add(Word);
        }

        if (Line.Count > 0)
        {
            Cues.Add(new Cue(Line[0].Start, Line[^1].End, string.Join(' ', Line.Select(Item => Item.Text)), [.. Line.Select(Item => Item.Start)]));
        }

        return Cues;
    }
}
