using System.Diagnostics;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Sequence.App.Services;

internal static class McpBridge
{
    public static bool IsRequested(string[] Arguments) => Arguments.FirstOrDefault() == "--mcp";

    public static string SettingsPath => Path.Combine(Config.DataFolder, "Plugins", "McpServer.json");

    public static async Task<int> RunAsync(TextReader Input, TextWriter Output, string Settings, Func<bool>? Launch, TimeSpan Patience)
    {
        using HttpClient Client = new() { Timeout = TimeSpan.FromMinutes(10) };
        bool Launched = false;
        while (await Input.ReadLineAsync() is { } Line)
        {
            if (Line.Trim().Length == 0)
            {
                continue;
            }

            JsonNode? Id = null;
            try
            {
                Id = JsonNode.Parse(Line)?["id"]?.DeepClone();
            }
            catch (JsonException)
            {
            }

            string? Reply = null;
            Stopwatch Waited = Stopwatch.StartNew();
            while (true)
            {
                try
                {
                    Reply = await ForwardAsync(Client, Line, Settings);
                    break;
                }
                catch (HttpRequestException) when (Waited.Elapsed < Patience)
                {
                    if (!Launched && Launch is not null)
                    {
                        Launched = Launch();
                    }

                    await Task.Delay(500);
                }
                catch (Exception Error) when (Error is HttpRequestException or IOException or JsonException or UnauthorizedAccessException)
                {
                    Reply = Id is null ? null : new JsonObject
                    {
                        ["jsonrpc"] = "2.0",
                        ["id"] = Id,
                        ["error"] = new JsonObject { ["code"] = -32000, ["message"] = "Sequence isn't open, or its AI app connector is off. Open Sequence and turn the connector on in Plugins > Manage plugins." }
                    }.ToJsonString();
                    break;
                }
            }

            if (Reply is not null)
            {
                await Output.WriteLineAsync(Reply);
                await Output.FlushAsync();
            }
        }

        return 0;
    }

    private static async Task<string?> ForwardAsync(HttpClient Client, string Message, string Settings)
    {
        if (!File.Exists(Settings))
        {
            throw new HttpRequestException("The connector hasn't started yet");
        }

        JsonNode Saved = JsonNode.Parse(await File.ReadAllTextAsync(Settings)) ?? throw new JsonException();
        using HttpRequestMessage Request = new(HttpMethod.Post, $"http://127.0.0.1:{Saved["Port"]!.GetValue<int>()}/mcp") { Content = new StringContent(Message, Encoding.UTF8, "application/json") };
        Request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {Saved["Token"]!.GetValue<string>()}");
        Request.Headers.Accept.ParseAdd("application/json, text/event-stream");
        using HttpResponseMessage Response = await Client.SendAsync(Request);
        string Text = await Response.Content.ReadAsStringAsync();
        if (!Response.IsSuccessStatusCode)
        {
            throw new IOException($"The connector answered {(int)Response.StatusCode}");
        }

        return Text.Length > 0 ? Text : null;
    }

    public static int Run()
    {
        using StreamReader Input = new(Console.OpenStandardInput(), new UTF8Encoding(false));
        using StreamWriter Output = new(Console.OpenStandardOutput(), new UTF8Encoding(false)) { NewLine = "\n" };
        bool Open() => Process.GetProcessesByName("Sequence").Length > 1 || Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true }) is not null;
        return Task.Run(() => RunAsync(Input, Output, SettingsPath, Open, TimeSpan.FromSeconds(60))).GetAwaiter().GetResult();
    }
}
