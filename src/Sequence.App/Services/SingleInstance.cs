using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Sequence.App.Services;

public static class SingleInstance
{
    private static readonly string Name = $"Sequence-{Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(Config.DataFolder).ToLowerInvariant())))[..16]}";
    private static Mutex? Held;

    public static bool TryClaim()
    {
        Held = new Mutex(true, Name, out bool Created);
        return Created;
    }

    public static bool Forward(IEnumerable<string> Arguments)
    {
        try
        {
            AllowSetForegroundWindow(-1);
            using NamedPipeClientStream Pipe = new(".", Name, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            Pipe.Connect(3000);
            using StreamWriter Writer = new(Pipe);
            Writer.Write(string.Join('\n', Arguments.Select(Argument => File.Exists(Argument) ? Path.GetFullPath(Argument) : Argument)));
            return true;
        }
        catch (Exception Error) when (Error is IOException or TimeoutException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static async Task ListenAsync(Action<string[]> Received)
    {
        while (true)
        {
            try
            {
                using NamedPipeServerStream Pipe = new(Name, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await Pipe.WaitForConnectionAsync();
                using StreamReader Reader = new(Pipe);
                Received((await Reader.ReadToEndAsync()).Split('\n', StringSplitOptions.RemoveEmptyEntries));
            }
            catch (Exception Error) when (Error is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(1000);
            }
        }
    }

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int ProcessId);
}
