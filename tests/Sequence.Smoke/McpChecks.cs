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
        Check(!Server.Running && Host.Commands.Any(Command => Command.Id == "sequence.mcp.start"), "The MCP server should wait to be started from a command");
        Server.Start(0);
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
        Server.Stop();
        Check(!Server.Running, "Stopping should close the server");
    });

    private static void Check(bool Condition, string Message)
    {
        if (!Condition)
        {
            throw new InvalidOperationException(Message);
        }
    }
}
