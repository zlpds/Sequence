using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace Sequence.App.Services;

public sealed class DiscordPresence : IDisposable
{
    private readonly string ApplicationId;
    private readonly string PipePrefix;
    private readonly SemaphoreSlim Gate = new(1, 1);
    private readonly long Started = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    private NamedPipeClientStream? Pipe;
    private (string Details, string State, string Image)? Wanted;
    private DateTime NextAttempt = DateTime.MinValue;
    private bool Enabled;

    public DiscordPresence(string ApplicationId, string PipePrefix = "discord-ipc-")
    {
        this.ApplicationId = ApplicationId;
        this.PipePrefix = PipePrefix;
    }

    public bool IsAvailable => ApplicationId.Length > 0;
    public bool IsConnected => Pipe?.IsConnected == true;

    public Task SetEnabledAsync(bool Value)
    {
        Enabled = Value && IsAvailable;
        NextAttempt = DateTime.MinValue;
        return Enabled ? SendAsync() : DisconnectAsync();
    }

    public Task ShowAsync(string Details, string State, string Image = "editing")
    {
        Wanted = (Details, State, Image);
        return Enabled ? SendAsync() : Task.CompletedTask;
    }

    public void Dispose() => Task.Run(DisconnectAsync).Wait(TimeSpan.FromSeconds(1));

    private async Task SendAsync()
    {
        await Gate.WaitAsync();
        try
        {
            if (!Enabled || Wanted is not { } Activity)
            {
                return;
            }

            if (!IsConnected && !await ConnectAsync())
            {
                return;
            }

            object Payload = new
            {
                cmd = "SET_ACTIVITY",
                nonce = Guid.NewGuid().ToString(),
                args = new
                {
                    pid = Environment.ProcessId,
                    activity = new
                    {
                        details = Activity.Details,
                        state = Activity.State,
                        timestamps = new { start = Started },
                        assets = new { large_image = "sequence", large_text = $"Sequence {UpdateService.CurrentVersionText}", small_image = Activity.Image, small_text = Activity.State },
                        buttons = new[] { new { label = "Get Sequence", url = $"{Config.ReleasesUrl}/latest" } }
                    }
                }
            };
            await WriteAsync(1, Payload);
        }
        catch (Exception Error) when (Error is IOException or ObjectDisposedException or InvalidOperationException or TimeoutException)
        {
            Close();
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task<bool> ConnectAsync()
    {
        if (DateTime.UtcNow < NextAttempt)
        {
            return false;
        }

        NextAttempt = DateTime.UtcNow.AddSeconds(30);
        for (int Index = 0; Index < 10; Index++)
        {
            NamedPipeClientStream Candidate = new(".", $"{PipePrefix}{Index}", PipeDirection.InOut, PipeOptions.Asynchronous);
            try
            {
                using CancellationTokenSource Timeout = new(TimeSpan.FromMilliseconds(150));
                await Candidate.ConnectAsync(Timeout.Token);
                Pipe = Candidate;
                await WriteAsync(0, new { v = 1, client_id = ApplicationId });
                await ReadAsync();
                return true;
            }
            catch (Exception Error) when (Error is IOException or OperationCanceledException or TimeoutException or UnauthorizedAccessException)
            {
                Candidate.Dispose();
                Pipe = null;
            }
        }

        return false;
    }

    private async Task DisconnectAsync()
    {
        await Gate.WaitAsync();
        try
        {
            if (IsConnected)
            {
                await WriteAsync(1, new { cmd = "SET_ACTIVITY", nonce = Guid.NewGuid().ToString(), args = new { pid = Environment.ProcessId } });
            }
        }
        catch (Exception Error) when (Error is IOException or ObjectDisposedException or InvalidOperationException)
        {
        }
        finally
        {
            Close();
            Gate.Release();
        }
    }

    private void Close()
    {
        Pipe?.Dispose();
        Pipe = null;
    }

    private async Task WriteAsync(int Opcode, object Body)
    {
        byte[] Json = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(Body));
        byte[] Frame = new byte[8 + Json.Length];
        BinaryPrimitives.WriteInt32LittleEndian(Frame, Opcode);
        BinaryPrimitives.WriteInt32LittleEndian(Frame.AsSpan(4), Json.Length);
        Json.CopyTo(Frame, 8);
        using CancellationTokenSource Timeout = new(TimeSpan.FromSeconds(1));
        await Pipe!.WriteAsync(Frame, Timeout.Token);
        await Pipe.FlushAsync(Timeout.Token);
    }

    private async Task ReadAsync()
    {
        byte[] Header = new byte[8];
        using CancellationTokenSource Timeout = new(TimeSpan.FromSeconds(1));
        await Pipe!.ReadExactlyAsync(Header, Timeout.Token);
        byte[] Body = new byte[Math.Clamp(BinaryPrimitives.ReadInt32LittleEndian(Header.AsSpan(4)), 0, 1 << 20)];
        await Pipe.ReadExactlyAsync(Body, Timeout.Token);
    }
}
