using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Sequence.PluginSdk;

namespace McpServer;

public sealed class McpServerPlugin : ISequencePlugin, IDisposable
{
    private const int DefaultPort = 47420;
    private const string Protocol = "2025-06-18";
    private static readonly string[] Protocols = ["2025-06-18", "2025-03-26", "2024-11-05"];
    private IPluginHost? Host;
    private TcpListener? Listener;
    private CancellationTokenSource? Stopping;

    public string Name => "MCP server";
    public Version Version => new(1, 0);
    public string Author => "Sequence";
    public string Description => "Lets an AI app you choose read and edit the open project over the Model Context Protocol. Nothing listens until you start it, and only this computer can connect.";
    public Version MinimumApiVersion => new(1, 5);

    public string Token { get; private set; } = "";
    public int Port { get; private set; }
    public bool Running => Listener is not null;

    public void Initialize(IPluginHost Host)
    {
        this.Host = Host;
        Host.RegisterCommand(new Command("sequence.mcp.start", "Start the MCP server for AI apps", async () =>
        {
            Start(DefaultPort);
            string Notes = Path.Combine(Host.PluginDataPath, "MCP connection.txt");
            Directory.CreateDirectory(Host.PluginDataPath);
            await File.WriteAllTextAsync(Notes, Connection());
            Process.Start(new ProcessStartInfo(Notes) { UseShellExecute = true });
        }));
        Host.RegisterCommand(new Command("sequence.mcp.stop", "Stop the MCP server", () =>
        {
            Stop();
            return Task.CompletedTask;
        }));
    }

    public string Connection() => $"""
        Sequence is listening for MCP clients on this computer only.

        Address: http://127.0.0.1:{Port}/mcp
        Header:  Authorization: Bearer {Token}

        Claude Code:
          claude mcp add --transport http sequence http://127.0.0.1:{Port}/mcp --header "Authorization: Bearer {Token}"

        Apps that only start servers themselves can bridge with mcp-remote:
          npx mcp-remote http://127.0.0.1:{Port}/mcp --header "Authorization: Bearer {Token}"

        The token changes every time you start the server. Stop it from the command palette.
        """;

    public void Start(int Wanted)
    {
        if (Listener is not null)
        {
            return;
        }

        Token = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
        Listener = new TcpListener(IPAddress.Loopback, Wanted);
        Listener.Start();
        Port = ((IPEndPoint)Listener.LocalEndpoint).Port;
        Stopping = new CancellationTokenSource();
        _ = AcceptAsync(Listener, Stopping.Token);
        Host?.WriteLog($"MCP server listening on 127.0.0.1:{Port}");
    }

    public void Stop()
    {
        Stopping?.Cancel();
        Listener?.Stop();
        (Listener, Stopping) = (null, null);
        Host?.WriteLog("MCP server stopped");
    }

    public void Dispose() => Stop();

    private async Task AcceptAsync(TcpListener Server, CancellationToken Cancellation)
    {
        while (!Cancellation.IsCancellationRequested)
        {
            TcpClient Client;
            try
            {
                Client = await Server.AcceptTcpClientAsync(Cancellation);
            }
            catch (Exception Error) when (Error is OperationCanceledException or ObjectDisposedException or SocketException)
            {
                return;
            }

            _ = Task.Run(() => ServeAsync(Client, Cancellation), Cancellation);
        }
    }

    private async Task ServeAsync(TcpClient Client, CancellationToken Cancellation)
    {
        using (Client)
        {
            NetworkStream Stream = Client.GetStream();
            (string Method, string Path, Dictionary<string, string> Headers, byte[] Body)? Request = await ReadAsync(Stream, Cancellation);
            if (Request is not { } Asked)
            {
                return;
            }

            (int Status, string? Reply) = Answer(Asked.Method, Asked.Path, Asked.Headers, Asked.Body);
            byte[] Content = Encoding.UTF8.GetBytes(Reply ?? "");
            string Head = $"HTTP/1.1 {Status} {(Status switch { 200 => "OK", 202 => "Accepted", 401 => "Unauthorized", 403 => "Forbidden", 404 => "Not Found", 405 => "Method Not Allowed", _ => "Bad Request" })}\r\n"
                + (Reply is null ? "" : "Content-Type: application/json\r\n") + $"Content-Length: {Content.Length}\r\nConnection: close\r\n\r\n";
            await Stream.WriteAsync(Encoding.ASCII.GetBytes(Head), Cancellation);
            await Stream.WriteAsync(Content, Cancellation);
        }
    }

    private static async Task<(string, string, Dictionary<string, string>, byte[])?> ReadAsync(NetworkStream Stream, CancellationToken Cancellation)
    {
        List<byte> Head = [];
        byte[] One = new byte[1];
        while (Head.Count < 16384)
        {
            if (await Stream.ReadAsync(One, Cancellation) == 0)
            {
                return null;
            }

            Head.Add(One[0]);
            if (Head.Count >= 4 && Head[^1] == '\n' && Head[^2] == '\r' && Head[^3] == '\n' && Head[^4] == '\r')
            {
                break;
            }
        }

        string[] Lines = Encoding.ASCII.GetString([.. Head]).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        string[] First = Lines.FirstOrDefault()?.Split(' ') ?? [];
        if (First.Length < 2)
        {
            return null;
        }

        Dictionary<string, string> Headers = new(StringComparer.OrdinalIgnoreCase);
        foreach (string Line in Lines.Skip(1))
        {
            int Colon = Line.IndexOf(':');
            if (Colon > 0)
            {
                Headers[Line[..Colon].Trim()] = Line[(Colon + 1)..].Trim();
            }
        }

        int Length = Headers.TryGetValue("Content-Length", out string? Value) && int.TryParse(Value, out int Parsed) ? Math.Clamp(Parsed, 0, 4 << 20) : 0;
        byte[] Body = new byte[Length];
        await Stream.ReadExactlyAsync(Body, Cancellation);
        return (First[0], First[1], Headers, Body);
    }

    private (int Status, string? Reply) Answer(string Method, string Path, Dictionary<string, string> Headers, byte[] Body)
    {
        if (Headers.TryGetValue("Origin", out string? Origin) && !Origin.StartsWith("http://127.0.0.1", StringComparison.Ordinal) && !Origin.StartsWith("http://localhost", StringComparison.Ordinal))
        {
            return (403, null);
        }

        if (!Headers.TryGetValue("Authorization", out string? Bearer) || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(Bearer), Encoding.UTF8.GetBytes($"Bearer {Token}")))
        {
            return (401, null);
        }

        if (!Path.StartsWith("/mcp", StringComparison.Ordinal))
        {
            return (404, null);
        }

        if (Method != "POST")
        {
            return (405, null);
        }

        JsonNode? Message;
        try
        {
            Message = JsonNode.Parse(Body);
        }
        catch (JsonException)
        {
            return (400, Error(null, -32700, "That isn't JSON"));
        }

        if (Message?["method"]?.GetValue<string>() is not { } Called)
        {
            return (202, null);
        }

        JsonNode? Id = Message["id"]?.DeepClone();
        if (Id is null)
        {
            return (202, null);
        }

        JsonNode? Arguments = Message["params"];
        try
        {
            JsonNode Result = Called switch
            {
                "initialize" => new JsonObject
                {
                    ["protocolVersion"] = Protocols.Contains(Arguments?["protocolVersion"]?.GetValue<string>()) ? Arguments!["protocolVersion"]!.GetValue<string>() : Protocol,
                    ["capabilities"] = new JsonObject { ["tools"] = new JsonObject { ["listChanged"] = false } },
                    ["serverInfo"] = new JsonObject { ["name"] = "sequence", ["version"] = "1.0.0" },
                    ["instructions"] = "Sequence is a video editor. Times are in seconds on the open timeline. Read the project first to get track numbers, clip ids and media ids."
                },
                "ping" => new JsonObject(),
                "tools/list" => new JsonObject { ["tools"] = new JsonArray([.. Tools.Select(Tool => Tool.Describe())]) },
                "tools/call" => Call(Arguments?["name"]?.GetValue<string>() ?? "", Arguments?["arguments"] as JsonObject ?? []),
                _ => throw new MissingMethodException(Called)
            };
            return (200, new JsonObject { ["jsonrpc"] = "2.0", ["id"] = Id, ["result"] = Result }.ToJsonString());
        }
        catch (MissingMethodException)
        {
            return (200, Error(Id, -32601, $"There's no method called {Called}"));
        }
    }

    private static string Error(JsonNode? Id, int Code, string Text) =>
        new JsonObject { ["jsonrpc"] = "2.0", ["id"] = Id, ["error"] = new JsonObject { ["code"] = Code, ["message"] = Text } }.ToJsonString();

    private JsonObject Call(string Name, JsonObject Input)
    {
        string Text;
        bool Failed = false;
        try
        {
            IProjectAccess Project = Host?.Project ?? throw new InvalidOperationException("No project is open");
            Text = Tools.FirstOrDefault(Tool => Tool.Name == Name)?.Run(Project, Input) ?? throw new ArgumentException($"There's no tool called {Name}");
        }
        catch (Exception Error) when (Error is ArgumentException or InvalidOperationException or FormatException or NotSupportedException or KeyNotFoundException or NullReferenceException)
        {
            (Text, Failed) = (Error.Message, true);
        }

        return new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = Text }), ["isError"] = Failed };
    }

    private static double Number(JsonObject Input, string Name) => Input[Name]?.GetValue<double>() ?? throw new ArgumentException($"{Name} is missing");

    private static string Words(JsonObject Input, string Name) => Input[Name]?.GetValue<string>() ?? throw new ArgumentException($"{Name} is missing");

    private static JsonObject Schema(params (string Name, string Type, string About)[] Fields) => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject(Fields.Select(Field => KeyValuePair.Create(Field.Name, (JsonNode?)new JsonObject { ["type"] = Field.Type, ["description"] = Field.About }))),
        ["required"] = new JsonArray([.. Fields.Select(Field => (JsonNode)Field.Name)])
    };

    private sealed record Tool(string Name, string About, JsonObject Input, Func<IProjectAccess, JsonObject, string> Run)
    {
        public JsonObject Describe() => new() { ["name"] = Name, ["description"] = About, ["inputSchema"] = Input.DeepClone() };
    }

    private static readonly IReadOnlyList<Tool> Tools =
    [
        new("read_project", "The open timeline: tracks with their clips, markers, media and the playhead", Schema(),
            (Project, _) => JsonSerializer.Serialize(Project.Read())),
        new("add_marker", "Add a marker", Schema(("time", "number", "Seconds"), ("name", "string", "What it marks")),
            (Project, Input) => Edit(Project, "Marker from an AI app", Editor => Editor.AddMarker(Number(Input, "time"), Words(Input, "name")))),
        new("add_clip", "Put media on a track", Schema(("media_id", "string", "Media id from read_project"), ("track", "integer", "Track number from read_project"), ("start", "number", "Seconds on the timeline"),
                ("in", "number", "Seconds into the media"), ("out", "number", "Seconds into the media")),
            (Project, Input) => Edit(Project, "Clip from an AI app", Editor => Editor.AddClip(new ClipRequest((int)Number(Input, "track"), Words(Input, "media_id"), Number(Input, "start"), Number(Input, "in"), Number(Input, "out"))))),
        new("add_text", "Add a text clip", Schema(("track", "integer", "A video track number"), ("start", "number", "Seconds"), ("duration", "number", "Seconds"), ("text", "string", "What it says")),
            (Project, Input) => Edit(Project, "Text from an AI app", Editor => Editor.AddText((int)Number(Input, "track"), Number(Input, "start"), Number(Input, "duration"), Words(Input, "text")))),
        new("move_clip", "Move a clip to a new start time", Schema(("clip_id", "string", "Clip id"), ("start", "number", "Seconds")),
            (Project, Input) => Edit(Project, "Moved by an AI app", Editor => Editor.MoveClip(Words(Input, "clip_id"), Number(Input, "start")))),
        new("trim_clip", "Change which part of its media a clip plays", Schema(("clip_id", "string", "Clip id"), ("in", "number", "Seconds into the media"), ("out", "number", "Seconds into the media")),
            (Project, Input) => Edit(Project, "Trimmed by an AI app", Editor => Editor.TrimClip(Words(Input, "clip_id"), Number(Input, "in"), Number(Input, "out")))),
        new("remove_clip", "Delete a clip", Schema(("clip_id", "string", "Clip id")),
            (Project, Input) => Edit(Project, "Removed by an AI app", Editor => Editor.RemoveClip(Words(Input, "clip_id")))),
        new("set_clip_property", "Set a number on a clip, such as Volume, Zoom, PositionX or FontSize", Schema(("clip_id", "string", "Clip id"), ("property", "string", "Property name"), ("value", "number", "New value")),
            (Project, Input) => Edit(Project, "Changed by an AI app", Editor => Editor.SetClipProperty(Words(Input, "clip_id"), Words(Input, "property"), Number(Input, "value")))),
        new("add_keyframe", "Animate a clip property with a keyframe", Schema(("clip_id", "string", "Clip id"), ("property", "string", "Property name"), ("time", "number", "Seconds from the clip's start"), ("value", "number", "Value at that time")),
            (Project, Input) => Edit(Project, "Keyframe from an AI app", Editor => Editor.AddKeyframe(Words(Input, "clip_id"), Words(Input, "property"), Number(Input, "time"), Number(Input, "value")))),
        new("set_playhead", "Move the playhead", Schema(("seconds", "number", "Seconds")),
            (Project, Input) => Edit(Project, "Playhead moved by an AI app", Editor => Editor.SetPlayhead(Number(Input, "seconds")))),
        new("set_range", "Mark an in and out range", Schema(("in", "number", "Seconds"), ("out", "number", "Seconds")),
            (Project, Input) => Edit(Project, "Range from an AI app", Editor => Editor.SetRange(Number(Input, "in"), Number(Input, "out"))))
    ];

    private static string Edit(IProjectAccess Project, string Description, Func<IProjectEditor, object?> Change)
    {
        object? Made = null;
        Project.Edit(Description, Editor => Made = Change(Editor));
        return Made is string Id ? Id : "Done";
    }

    private static string Edit(IProjectAccess Project, string Description, Action<IProjectEditor> Change) => Edit(Project, Description, Editor =>
    {
        Change(Editor);
        return null;
    });

    private sealed class Command(string Id, string DisplayName, Func<Task> Run) : IEditorCommand
    {
        public string Id { get; } = Id;
        public string DisplayName { get; } = DisplayName;
        public string Category => "AI";

        public Task ExecuteAsync(IReadOnlyDictionary<string, string> Context, CancellationToken CancellationToken) => Run();
    }
}
