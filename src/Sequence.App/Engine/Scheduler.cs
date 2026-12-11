using System.ComponentModel;
using System.Diagnostics;

namespace Sequence.App.Engine;

internal static class Scheduler
{
    private static int Running;

    public static volatile bool Playing;

    public static async Task<IDisposable> BackgroundAsync(CancellationToken Cancellation = default)
    {
        while (true)
        {
            int Current = Volatile.Read(ref Running);
            if (Current < (Playing ? 1 : int.MaxValue) && Interlocked.CompareExchange(ref Running, Current + 1, Current) == Current)
            {
                return new Lease();
            }

            await Task.Delay(50, Cancellation);
        }
    }

    public static void Lower(Process Process, ProcessPriorityClass Priority)
    {
        try
        {
            Process.PriorityClass = Priority;
        }
        catch (Exception Error) when (Error is InvalidOperationException or Win32Exception)
        {
        }
    }

    private sealed class Lease : IDisposable
    {
        private int Released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref Released, 1) == 0)
            {
                Interlocked.Decrement(ref Running);
            }
        }
    }
}
