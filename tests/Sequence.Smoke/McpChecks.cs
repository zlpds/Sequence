using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using McpServer;
using System.Windows.Media.Imaging;
using Sequence.App.Models;
using Sequence.App.Services;
using Sequence.App.ViewModels;

internal static class McpChecks
{
    public static Task RunAsync() => ProjectChecks.OnUi(async () =>
    {
        MainViewModel Editor = new();
        MediaAsset Camera = new() { Name = "Camera", FilePath = Environment.ProcessPath!, Kind = MediaKind.Video, Duration = 100, Width = 1920, Height = 1080, FramesPerSecond = 30 };
        Editor.Project.Assets.Add(Camera);
        PluginService Host = new(Path.Combine(Path.GetTempPath(), $"SequenceMcp-{Guid.NewGuid():N}")) { Project = new PluginProjectAccess(Editor) };
        using McpServerPlugin Server = new();
        Server.Initialize(Host);
        Check(Server.Running && Server.Token.Length >= 32 && Host.Commands.Any(Command => Command.Id == "sequence.mcp.connect"), "The AI app connector should start on its own with a key");
        string Settings = Path.Combine(Host.PluginDataPath, McpServerPlugin.SettingsName);
        Check(File.ReadAllText(Settings).Contains(Server.Token) && File.ReadAllText(Settings).Contains(Server.Port.ToString()), "The connector should save its port and key for the stdio bridge");
        string Connection = Server.Connection(@"C:\Apps\Sequence\Sequence.exe");
        Check(Connection.Contains("claude_desktop_config.json") && Connection.Contains(@"C:\\Apps\\Sequence\\Sequence.exe") && Connection.Contains("mcp_servers.sequence") && Connection.Contains($"/mcp/{Server.Token}"),
            "The connection note should cover Claude Desktop, Claude Code, ChatGPT and Codex");
        using HttpClient Client = new() { BaseAddress = new Uri($"http://127.0.0.1:{Server.Port}") };

        async Task<(HttpStatusCode Status, JsonNode? Reply)> Send(string Body, string? Token = null, string? Origin = null)
        {
            using HttpRequestMessage Request = new(HttpMethod.Post, "/mcp") { Content = new StringContent(Body, Encoding.UTF8, "application/json") };
            Request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {Token ?? Server.Token}");
            Request.Headers.Accept.ParseAdd("application/json, text/event-stream");
            if (Origin is not null)
            {
                Request.Headers.TryAddWithoutValidation("Origin", Origin);
            }

            using HttpResponseMessage Response = await Client.SendAsync(Request);
            string Text = await Response.Content.ReadAsStringAsync();
            return (Response.StatusCode, Text.Length > 0 ? JsonNode.Parse(Text) : null);
        }

        Task<(HttpStatusCode Status, JsonNode? Reply)> Call(string Tool, string Arguments) =>
            Send("{\"jsonrpc\":\"2.0\",\"id\":7,\"method\":\"tools/call\",\"params\":{\"name\":\"" + Tool + "\",\"arguments\":" + Arguments + "}}");

        Check((await Send("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{}}""", "wrong")).Status == HttpStatusCode.Unauthorized, "The MCP server should turn away requests without its token");
        Check((await Send("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{}}""", Origin: "https://example.com")).Status == HttpStatusCode.Forbidden, "The MCP server should turn away web pages");
        (HttpStatusCode Status, JsonNode? Hello) = await Send("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-03-26","capabilities":{},"clientInfo":{"name":"smoke","version":"1"}}}""");
        Check(Status == HttpStatusCode.OK && Hello?["result"]?["protocolVersion"]?.GetValue<string>() == "2025-03-26" && Hello["result"]?["capabilities"]?["tools"] is not null,
            "Initialize should agree a protocol version and offer tools");
        Check((await Send("""{"jsonrpc":"2.0","method":"notifications/initialized"}""")).Status == HttpStatusCode.Accepted, "Notifications should be accepted without a reply");
        JsonArray Tools = (await Send("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""")).Reply?["result"]?["tools"]?.AsArray() ?? [];
        Check(Tools.Count >= 10 && Tools.All(Tool => Tool?["inputSchema"]?["type"]?.GetValue<string>() == "object"), "Every tool should describe its input");

        JsonNode? Marked = (await Call("add_marker", """{"time":2.5,"name":"From the AI"}""")).Reply;
        Check(Marked?["result"]?["isError"]?.GetValue<bool>() == false && Editor.Project.Markers.Single().Name == "From the AI", "A tool call should edit the project");
        JsonNode? Placed = (await Call("add_clip", $$"""{"media_id":"{{Camera.Id}}","track":0,"start":1,"in":10,"out":14}""")).Reply;
        string ClipId = Placed?["result"]?["content"]?[0]?["text"]?.GetValue<string>() ?? "";
        Check(Editor.Project.AllClips.Any(Clip => Clip.Id.ToString() == ClipId && Clip.Start == 1), "Adding a clip should return its id");
        string Read = (await Call("read_project", "{}")).Reply?["result"]?["content"]?[0]?["text"]?.GetValue<string>() ?? "";
        Check(Read.Contains(ClipId) && Read.Contains("From the AI"), "Reading the project should show the new clip and marker");
        JsonNode? Bad = (await Call("remove_clip", """{"clip_id":"nothing"}""")).Reply;
        Check(Bad?["result"]?["isError"]?.GetValue<bool>() == true && Editor.Project.AllClips.Any(), "A bad tool call should report an error and change nothing");
        Editor.Undo();
        Check(!Editor.Project.AllClips.Any(), "Edits from an AI app should undo like any other");

        Check(Tools.All(Tool => Tool?["annotations"]?["readOnlyHint"] is not null) && Hello!["result"]?["instructions"]?.GetValue<string>().Contains("view_timeline") == true, "An AI app should be told how to work and which tools only look");
        await CheckCutAsync(Editor, async (Tool, Arguments) =>
        {
            JsonNode Result = (await Call(Tool, Arguments)).Reply!["result"]!;
            return (Result["isError"]!.GetValue<bool>(), Result["content"]![0]!);
        });

        using (HttpRequestMessage Keyed = new(HttpMethod.Post, $"/mcp/{Server.Token}") { Content = new StringContent("""{"jsonrpc":"2.0","id":9,"method":"ping"}""", Encoding.UTF8, "application/json") })
        using (HttpResponseMessage Answer = await Client.SendAsync(Keyed))
        {
            Check(Answer.StatusCode == HttpStatusCode.OK, "A tunnel address with the key in it should work without a header, as ChatGPT's connectors need");
        }

        using (HttpResponseMessage Guessed = await Client.PostAsync("/mcp/wrongkey", new StringContent("""{"jsonrpc":"2.0","id":9,"method":"ping"}""", Encoding.UTF8, "application/json")))
        {
            Check(Guessed.StatusCode == HttpStatusCode.Unauthorized, "A wrong key in the address should be refused");
        }

        StringWriter Bridged = new();
        await McpBridge.RunAsync(new StringReader("""
            {"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"claude","version":"1"}}}
            {"jsonrpc":"2.0","method":"notifications/initialized"}
            {"jsonrpc":"2.0","id":2,"method":"tools/list"}
            """), Bridged, Settings, null, TimeSpan.Zero);
        string[] Replies = Bridged.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Check(Replies.Length == 2 && JsonNode.Parse(Replies[1])?["result"]?["tools"]?.AsArray().Count >= 10, $"The stdio bridge should pass messages through for Claude Desktop and Codex, got {Bridged}");

        await Host.Commands.Single(Command => Command.Id == "sequence.mcp.stop").ExecuteAsync(new Dictionary<string, string>(), CancellationToken.None);
        Check(!Server.Running, "Turning the connector off should close it");
        StringWriter Refused = new();
        await McpBridge.RunAsync(new StringReader("""{"jsonrpc":"2.0","id":3,"method":"tools/list"}"""), Refused, Settings, null, TimeSpan.Zero);
        Check(JsonNode.Parse(Refused.ToString())?["error"]?["message"]?.GetValue<string>().Contains("Sequence isn't open") == true, "The bridge should say when the connector is off instead of hanging");
        using (McpServerPlugin Later = new())
        {
            Later.Initialize(new PluginService(Path.GetDirectoryName(Host.PluginDataPath)));
            Check(!Later.Running, "Turning the connector off should stick after a restart");
        }

        string OldKey = Server.Token;
        await Host.Commands.Single(Command => Command.Id == "sequence.mcp.token").ExecuteAsync(new Dictionary<string, string>(), CancellationToken.None);
        Check(Server.Token != OldKey && File.ReadAllText(Settings).Contains(Server.Token), "A new key should replace the old one");
    });

    private static async Task CheckCutAsync(MainViewModel Editor, Func<string, string, Task<(bool Failed, JsonNode Content)>> Call)
    {
        async Task<string> Do(string Tool, string Arguments)
        {
            (bool Failed, JsonNode Content) = await Call(Tool, Arguments);
            Check(!Failed, $"{Tool} {Arguments} failed: {Content}");
            return Content["text"]?.GetValue<string>() ?? "";
        }

        async Task<BitmapFrame> Look(string Tool, string Arguments)
        {
            (bool Failed, JsonNode Content) = await Call(Tool, Arguments);
            Check(!Failed && Content["type"]!.GetValue<string>() == "image", $"{Tool} should answer with a picture, got {Content}");
            return BitmapFrame.Create(new MemoryStream(Convert.FromBase64String(Content["data"]!.GetValue<string>())), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        }

        string Folder = Path.Combine(Path.GetTempPath(), $"SequenceFight-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Folder);
        try
        {
            string Fight = Path.Combine(Folder, "Fight.mp4");
            await MediaImportService.RunAsync(FfmpegExportService.FindFfmpeg()!, ["-y", "-f", "lavfi", "-i", "color=c=0x203040:s=640x360:r=30:d=8,drawbox=c=red:t=fill:enable='between(t,5,5.4)'",
                "-f", "lavfi", "-i", "sine=frequency=300:duration=8,volume='if(between(t,5,5.4),1,0.02)':eval=frame", "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", "-c:a", "aac", Fight]);
            MediaAsset Recording = MediaImportService.CreateAssets([Fight]).Single();
            await Editor.ImportAsync([Recording]);

            JsonArray Moments = JsonNode.Parse(await Do("find_moments", $$"""{"media_id":"{{Recording.Id}}","count":1}"""))!.AsArray();
            Check(Moments.Count == 2 && Moments.All(Hit => Math.Abs(Hit!["Time"]!.GetValue<double>() - 5) < 0.15), $"The loud red hit at 5 s should stand out in sound and picture, got {Moments.ToJsonString()}");
            BitmapFrame Wide = await Look("view_media", $$"""{"media_id":"{{Recording.Id}}","frames":9}""");
            Check(Wide.PixelWidth is > 1000 and <= 1560 && Wide.PixelHeight <= 1560, $"A contact sheet should be big enough to read and small enough to send, got {Wide.PixelWidth}x{Wide.PixelHeight}");
            Check(Middle(await Look("view_media", $$"""{"media_id":"{{Recording.Id}}","from":5.2,"to":5.2,"frames":1}""")) is { R: > 200, G: < 60 }, "Looking at the moment of the hit should show the hit");

            await Do("set_project", """{"property":"CanvasWidth","value":1080}""");
            await Do("set_project", """{"property":"CanvasHeight","value":1920}""");
            string Shot = await Do("add_clip", $$"""{"media_id":"{{Recording.Id}}","track":0,"start":0,"in":4,"out":7}""");
            Check(await Do("add_track", """{"kind":"Video"}""") == "0", "A new video track should come back as track 0");
            string Title = await Do("add_text", """{"track":0,"start":0,"duration":3,"text":"SNEAK PEEKS"}""");
            await Do("set_clip_property", $$"""{"clip_id":"{{Title}}","property":"TextColor","value":"#FFE14D"}""");
            await Do("set_clip_property", $$"""{"clip_id":"{{Title}}","property":"TextBold","value":true}""");
            await Do("set_clip_property", $$"""{"clip_id":"{{Shot}}","property":"Fit","value":"fill"}""");
            await Do("add_keyframe", $$"""{"clip_id":"{{Shot}}","property":"Zoom","time":1,"value":1.4,"easing":"EaseOut"}""");
            TimelineClip Placed = Editor.Project.AllClips.Single(Clip => Clip.Id.ToString() == Shot);
            TimelineClip Sound = Editor.Partners(Placed).Single();
            Check(Placed.Fit == FitMode.Fill && Editor.Project.AllClips.Single(Clip => Clip.Id.ToString() == Title) is { TextColor: "#FFE14D", TextBold: true }, "Any kind of clip setting should be reachable");
            Check(Middle(await Look("view_timeline", """{"from":2.5,"to":2.5,"frames":1}""")) is { R: > 150, G: > 100, B: < 160 } , "The finished picture should show the yellow title over the footage");

            string Second = await Do("split_clip", $$"""{"clip_id":"{{Shot}}","time":2}""");
            Check(Placed.End == 2 && Sound.End == 2 && Editor.Partners(Editor.Project.AllClips.Single(Clip => Clip.Id.ToString() == Second)).Single().Start == 2, "Splitting should cut the linked sound too and keep the halves paired");
            await Do("move_clip", $$"""{"clip_id":"{{Second}}","start":4}""");
            await Do("trim_clip", $$"""{"clip_id":"{{Shot}}","in":4.5,"out":5.5}""");
            Check(Sound is { InPoint: 4.5, OutPoint: 5.5 } && Editor.Project.AllClips.Count(Clip => Clip.Start == 4) == 2, "Moving and trimming should keep the sound with its picture");
            await Do("set_clip_property", $$"""{"clip_id":"{{Shot}}","property":"Speed","value":0.5}""");
            Check(Placed.Duration == 2 && Sound.Duration == 2, "Slow motion should slow the linked sound");
            Check((await Do("read_project", "{}")).Contains("\"Speed\":\"0.5\""), "Reading the project should show settings that were changed");

            foreach ((string Name, string Value) in new[] { ("TextColor", "\"yellow\""), ("Zoom", "\"big\""), ("Fit", "\"Stretch\""), ("FilePath", "\"C:/secret.txt\"") })
            {
                Check((await Call("set_clip_property", $$"""{"clip_id":"{{Shot}}","property":"{{Name}}","value":{{Value}}}""")).Failed, $"{Name} shouldn't take {Value}");
            }

            Check((await Call("set_project", """{"property":"FramesPerSecond","value":0}""")).Failed && Editor.Project.FramesPerSecond > 0, "A frame rate of zero should be refused and rolled back");
            await Do("remove_clip", $$"""{"clip_id":"{{Second}}"}""");
            await Do("remove_track", """{"track":0}""");
            Check(!Editor.Project.AllClips.Any(Clip => Clip.Start == 4) && Editor.Project.Tracks.Count(Track => Track.Kind == TrackKind.Video) == 1 && (await Call("remove_track", """{"track":0}""")).Failed, "Removing should take linked sound along, and the last video track should stay");
            await CheckManyAsync(Editor, Recording, Do, Call);
            await CheckSoundAsync(Editor, Recording, Folder, Do);
        }
        finally
        {
            Directory.Delete(Folder, true);
        }
    }

    private static async Task CheckManyAsync(MainViewModel Editor, MediaAsset Recording, Func<string, string, Task<string>> Do, Func<string, string, Task<(bool Failed, JsonNode Content)>> Call)
    {
        string State() => ProjectService.Snapshot(Editor.Project);
        string Before = State();
        string Batch = $$$"""
            {"steps":[
                {"tool":"add_track","arguments":{"kind":"Video"}},
                {"tool":"add_clip","arguments":{"media_id":"{{{Recording.Id}}}","track":"$1","start":20,"in":0,"out":2}},
                {"tool":"add_track","arguments":{"kind":"Audio"}},
                {"tool":"remove_track","arguments":{"track":"$3"}},
                {"tool":"add_effect","arguments":{"clip_id":"$2","effect":"Blur"}},
                {"tool":"add_keyframe","arguments":{"clip_id":"$2","property":"fx:$5:Radius","time":1,"value":4}},
                {"tool":"add_text","arguments":{"track":0,"start":30,"duration":1,"text":"$1 deal"}}
            ]}
            """;
        JsonArray Results = JsonNode.Parse(await Do("edit_many", Batch))!.AsArray();
        TimelineClip Placed = Editor.Project.AllClips.Single(Clip => Clip.Id.ToString() == Results[1]!.GetValue<string>());
        Check(Results.Count == 7 && Placed.Effects.Count == 1 && Placed.Animation.Single().Property == $"fx:{Results[4]}:Radius" && Editor.Project.AllClips.Any(Clip => Clip.Text == "$1 deal"),
            "Later steps should be able to use what earlier steps made, and words should be left alone");
        Editor.Undo();
        Check(State() == Before, "One undo should take back every step, even after a track was removed on the way");

        (bool Failed, JsonNode Content) = await Call("edit_many", """{"steps":[{"tool":"add_marker","arguments":{"time":1,"name":"Kept?"}},{"tool":"remove_clip","arguments":{"clip_id":"nothing"}}]}""");
        Check(Failed && Content["text"]!.GetValue<string>().StartsWith("Step 2 (remove_clip)", StringComparison.Ordinal) && State() == Before, $"A failing step should name itself and undo the ones before it, got {Content}");
        Check((await Call("edit_many", """{"steps":[{"tool":"edit_many","arguments":{"steps":[]}}]}""")).Failed && (await Call("edit_many", """{"steps":[{"tool":"remove_clip","arguments":{"clip_id":"$1"}}]}""")).Failed, "Steps can't nest or point at themselves");

        string Early = await Do("add_clip", $$"""{"media_id":"{{Recording.Id}}","track":0,"start":40,"in":0,"out":2}""");
        string Late = await Do("add_clip", $$"""{"media_id":"{{Recording.Id}}","track":0,"start":42,"in":0,"out":3}""");
        await Do("trim_clip", $$"""{"clip_id":"{{Early}}","in":0,"out":3}""");
        TimelineClip Next = Editor.Project.AllClips.Single(Clip => Clip.Id.ToString() == Late);
        Check(Next is { Start: 43, End: 45 } && Editor.Partners(Next).Single() is { Start: 43, End: 45 }, $"Lengthening a clip should take the room from the next one instead of overlapping it, got {Next.Start} to {Next.End}");

        Track Picture = Editor.TrackOf(Next);
        Track Sound = Editor.TrackOf(Editor.Partners(Next).Single());
        foreach (Track Locked in new[] { Picture, Sound })
        {
            int Index = Editor.Project.Tracks.IndexOf(Locked);
            await Do("set_track", $$"""{"track":{{Index}},"property":"Locked","value":true}""");
            string Guarded = State();
            foreach ((string Tool, string Arguments) in new[]
            {
                ("move_clip", $$"""{"clip_id":"{{Late}}","start":50}"""), ("trim_clip", $$"""{"clip_id":"{{Late}}","in":1,"out":2}"""), ("remove_clip", $$"""{"clip_id":"{{Late}}"}"""),
                ("split_clip", $$"""{"clip_id":"{{Late}}","time":44}"""), ("set_clip_property", $$"""{"clip_id":"{{Late}}","property":"Speed","value":2}"""),
                ("add_clip", $$"""{"media_id":"{{Recording.Id}}","track":{{Editor.Project.Tracks.IndexOf(Picture)}},"start":60,"in":0,"out":1}""")
            })
            {
                (bool Refused, JsonNode Reason) = await Call(Tool, Arguments);
                Check(Refused && Reason["text"]!.GetValue<string>().Contains("is locked") && State() == Guarded, $"{Tool} shouldn't touch {Locked.Name} while it's locked, got {Reason}");
            }

            await Do("set_track", $$"""{"track":{{Index}},"property":"Locked","value":false}""");
        }

        await Do("remove_clip", $$"""{"clip_id":"{{Late}}"}""");
        await Do("remove_clip", $$"""{"clip_id":"{{Early}}"}""");
    }

    private static async Task CheckSoundAsync(MainViewModel Editor, MediaAsset Recording, string Folder, Func<string, string, Task<string>> Do)
    {
        string Song = Path.Combine(Folder, "Song.wav");
        await MediaImportService.RunAsync(FfmpegExportService.FindFfmpeg()!, ["-y", "-f", "lavfi", "-i", "aevalsrc='0.8*sin(2*PI*800*t)*lt(mod(t,0.5),0.05)':d=12", Song]);
        MediaAsset Music = MediaImportService.CreateAssets([Song]).Single();
        await Editor.ImportAsync([Music]);
        List<double> Beats = [.. JsonNode.Parse(await Do("find_beats", $$"""{"media_id":"{{Music.Id}}","from":2}"""))!.AsArray().Select(Beat => Beat!.GetValue<double>())];
        Check(Beats.Count is >= 18 and <= 21 && Beats.All(Beat => Beat >= 2 && Math.Abs(Beat * 2 - Math.Round(Beat * 2)) < 0.1), $"A click every half second should give beats every half second, got {string.Join(", ", Beats)}");

        string Shot = await Do("add_clip", $$"""{"media_id":"{{Recording.Id}}","track":0,"start":100,"in":0,"out":8}""");
        TimelineClip Voice = Editor.Partners(Editor.Project.AllClips.Single(Clip => Clip.Id.ToString() == Shot)).Single();
        int Index = Editor.Project.Tracks.IndexOf(Editor.TrackOf(Voice));
        JsonNode Heard = JsonNode.Parse(await Do("listen", """{"from":100,"to":108,"steps":16}"""))!;
        double[] Mix = [.. Heard["Mix"]!.AsArray().Select(Level => Level!.GetValue<double>())];
        JsonNode Lane = Heard["Tracks"]!.AsArray().Single()!;
        Check(Mix.Length == 16 && Heard["Times"]![10]!.GetValue<double>() == 105 && Mix[10] > Mix[4] + 20 && Lane["Index"]!.GetValue<int>() == Index && Heard["Peak"]!.GetValue<double>() <= 0,
            $"Listening should show the loud half second at 105 and which track it's on, got {Heard.ToJsonString()}");
        await Do("set_track", $$"""{"track":{{Index}},"property":"VolumeDb","value":-20}""");
        double Quieter = JsonNode.Parse(await Do("listen", """{"from":100,"to":108,"steps":16}"""))!["Mix"]![10]!.GetValue<double>();
        Check(Math.Abs(Mix[10] - 20 - Quieter) < 0.5, $"Turning a track down 20 dB should show in what's heard, got {Mix[10]} then {Quieter}");
    }

    private static System.Windows.Media.Color Middle(BitmapSource Picture)
    {
        FormatConvertedBitmap Plain = new(Picture, System.Windows.Media.PixelFormats.Bgr32, null, 0);
        byte[] Pixels = new byte[Plain.PixelWidth * Plain.PixelHeight * 4];
        Plain.CopyPixels(Pixels, Plain.PixelWidth * 4, 0);
        IEnumerable<int> Band = Enumerable.Range(Plain.PixelWidth / 4, Plain.PixelWidth / 2).Select(X => (Plain.PixelHeight / 2 * Plain.PixelWidth + X) * 4);
        int Brightest = Band.MaxBy(At => Pixels[At + 2] + Pixels[At + 1]);
        return System.Windows.Media.Color.FromRgb(Pixels[Brightest + 2], Pixels[Brightest + 1], Pixels[Brightest]);
    }

    public static async Task CheckBuiltInsAsync()
    {
        string App = Path.Combine(Path.GetTempPath(), $"SequenceBuiltIns-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(App, "extras"));
        File.Copy(Path.Combine(AppContext.BaseDirectory, "McpServer.dll"), Path.Combine(App, "extras", "McpServer.dll"));
        File.WriteAllText(Path.Combine(App, "extras", Sequence.App.Config.VoiceModelFile), "model");
        PluginService Host = new(Path.Combine(App, "data"));
        BuiltIns Built = new(App, Host);
        BuiltIn Voice = Built.Items.Single(Item => Item.Id == BuiltIns.Voice);
        BuiltIn Mcp = Built.Items.Single(Item => Item.Id == BuiltIns.Mcp);
        Check(!Voice.Installed && Voice.CanInstall && !Built.Components.Contains("voice"), "A missing extra should offer to install");
        await Built.InstallAsync(Voice, new Progress<string>(), CancellationToken.None);
        await Built.InstallAsync(Mcp, new Progress<string>(), CancellationToken.None);
        Check(Voice.Installed && Mcp.Installed && Built.Components.StartsWith("main,mcp,voice", StringComparison.Ordinal) && Host.Records.Any(Record => Record.State == PluginState.Loaded),
            $"Installing extras should put them in place and load the connector, got {Built.Components}");
        Built.Remove(Voice);
        Built.Remove(Mcp);
        Check(!Voice.Installed && !Mcp.Installed && Built.Components == "main" + (Transcriber.IsInstalled ? ",speech" : "") + (File.Exists(BuiltIns.DesktopShortcut) ? ",desktop" : "") && Host.Records.Count == 0,
            $"Removing extras should take them out and unload the connector, got {Built.Components}");

        string Root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(Root, "installer", "Sequence.iss")))
        {
            Root = Path.GetDirectoryName(Root.TrimEnd(Path.DirectorySeparatorChar))!;
        }

        string Script = File.ReadAllText(Path.Combine(Root, "installer", "Sequence.iss"));
        SpeechModel Fast = Sequence.App.Config.SpeechModels[0];
        Check(Script.Contains(Sequence.App.Config.SpeechEngineUrl) && Script.Contains(Sequence.App.Config.SpeechEngineSha256) && Script.Contains(Sequence.App.Config.SpeechModelUrl + Fast.File) && Script.Contains(Fast.Sha256),
            "The installer should download the same speech engine and model, with the same hashes, as the app");
    }

    private static void Check(bool Condition, string Message)
    {
        if (!Condition)
        {
            throw new InvalidOperationException(Message);
        }
    }
}
