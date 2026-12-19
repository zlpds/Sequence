using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using McpServer;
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
