using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Text;

namespace Sequence.App.Services;

public static class Vst3Plugins
{
    public static IEnumerable<string> Folders =>
    [
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles), "VST3"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Common", "VST3")
    ];

    public static IReadOnlyList<string> Installed() => Folders
        .Where(Directory.Exists)
        .SelectMany(Folder => Directory.EnumerateFileSystemEntries(Folder, "*.vst3", SearchOption.TopDirectoryOnly))
        .Order(StringComparer.OrdinalIgnoreCase)
        .ToList();

    public static string Binary(string PluginPath)
    {
        if (!Directory.Exists(PluginPath))
        {
            return PluginPath;
        }

        string Inner = Path.Combine(PluginPath, "Contents", "x86_64-win", Path.GetFileName(PluginPath));
        return File.Exists(Inner) ? Inner : Directory.EnumerateFiles(Path.Combine(PluginPath, "Contents"), "*.vst3", SearchOption.AllDirectories).FirstOrDefault() ?? Inner;
    }
}

public sealed unsafe class Vst3Bridge : IDisposable
{
    public const int MaximumFrames = 4096;
    private const int HeaderBytes = 64;
    private readonly System.Diagnostics.Process? Host;
    private readonly MemoryMappedFile? Memory;
    private readonly MemoryMappedViewAccessor? View;
    private readonly EventWaitHandle? Go;
    private readonly EventWaitHandle? Done;
    private byte* Shared;

    public static event Action<string>? Failure;

    public Vst3Bridge(string PluginPath, int Channels, int Rate)
    {
        this.Channels = Channels;
        string Name = $"SequenceVst3-{Environment.ProcessId}-{Guid.NewGuid():N}";
        try
        {
            Memory = MemoryMappedFile.CreateNew(Name, HeaderBytes + MaximumFrames * Channels * sizeof(float));
            View = Memory.CreateViewAccessor();
            View.SafeMemoryMappedViewHandle.AcquirePointer(ref Shared);
            Go = new EventWaitHandle(false, EventResetMode.AutoReset, $"{Name}-go");
            Done = new EventWaitHandle(false, EventResetMode.AutoReset, $"{Name}-done");
            string Executable = Path.Combine(AppContext.BaseDirectory, "Sequence.exe");
            ProcessStartInfo Start = new(File.Exists(Executable) ? Executable : Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
            foreach (string Argument in new[] { "--vst-host", Vst3Plugins.Binary(PluginPath), Name, Channels.ToString(), Rate.ToString() })
            {
                Start.ArgumentList.Add(Argument);
            }

            Host = System.Diagnostics.Process.Start(Start)!;
            Host.ErrorDataReceived += (_, Line) =>
            {
                if (!string.IsNullOrWhiteSpace(Line.Data))
                {
                    Message = Line.Data;
                }
            };
            Host.BeginErrorReadLine();
            if (!Done.WaitOne(TimeSpan.FromSeconds(15)) || Host.HasExited)
            {
                Fail($"{Path.GetFileNameWithoutExtension(PluginPath)} didn't start{(Message.Length > 0 ? $": {Message}" : "")}");
            }
        }
        catch (Exception Error) when (Error is IOException or System.ComponentModel.Win32Exception or InvalidOperationException or UnauthorizedAccessException)
        {
            Fail($"{Path.GetFileNameWithoutExtension(PluginPath)} couldn't start: {Error.Message}");
        }

        this.PluginPath = PluginPath;
    }

    public string PluginPath { get; }
    public int Channels { get; }
    internal int HostId => Host?.Id ?? 0;
    public bool Failed { get; private set; }
    public string Message { get; private set; } = "";

    public bool Process(float[] Samples, int Frames)
    {
        if (Failed || Host is null || Go is null || Done is null)
        {
            return false;
        }

        for (int Offset = 0; Offset < Frames; Offset += MaximumFrames)
        {
            int Count = Math.Min(MaximumFrames, Frames - Offset);
            *(int*)Shared = Count;
            Marshal.Copy(Samples, Offset * Channels, (nint)(Shared + HeaderBytes), Count * Channels);
            Go.Set();
            if (!Done.WaitOne(TimeSpan.FromMilliseconds(500)) || Host.HasExited)
            {
                Fail($"{Path.GetFileNameWithoutExtension(PluginPath)} stopped responding, so Sequence turned it off");
                return false;
            }

            Marshal.Copy((nint)(Shared + HeaderBytes), Samples, Offset * Channels, Count * Channels);
        }

        return true;
    }

    private void Fail(string Reason)
    {
        Failed = true;
        Message = Reason;
        try
        {
            if (Host is { HasExited: false })
            {
                Host.Kill(true);
            }
        }
        catch (Exception Error) when (Error is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
        }

        Failure?.Invoke(Reason);
    }

    public void Dispose()
    {
        if (Host is { HasExited: false })
        {
            *(int*)Shared = -1;
            Go?.Set();
            if (!Host.WaitForExit(1000))
            {
                Host.Kill(true);
            }
        }

        Host?.Dispose();
        if (Shared != null)
        {
            View!.SafeMemoryMappedViewHandle.ReleasePointer();
            Shared = null;
        }

        View?.Dispose();
        Memory?.Dispose();
        Go?.Dispose();
        Done?.Dispose();
    }
}

public static unsafe class Vst3Runner
{
    private static readonly Guid ComponentId = new("E831FF31-F2D5-4301-928E-BBEE25697802");
    private static readonly Guid ProcessorId = new("42043F99-B7DA-453C-A569-E79D9AAEC33D");
    private static readonly Guid UnknownId = new("00000000-0000-0000-C000-000000000046");
    private static readonly Guid ApplicationId = new("58E595CC-DB2D-4969-8B6A-AF8C36A664E5");

    [StructLayout(LayoutKind.Sequential)]
    private struct ClassInfo
    {
        public Guid Id;
        public int Cardinality;
        public fixed byte Category[32];
        public fixed byte Name[64];
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Setup
    {
        public int Mode;
        public int SampleSize;
        public int MaximumBlock;
        public double Rate;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Buses
    {
        public int Channels;
        public ulong Silence;
        public float** Buffers;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Data
    {
        public int Mode;
        public int SampleSize;
        public int Samples;
        public int Inputs;
        public int Outputs;
        public Buses* InputBuses;
        public Buses* OutputBuses;
        public nint InputChanges;
        public nint OutputChanges;
        public nint InputEvents;
        public nint OutputEvents;
        public nint Context;
    }

    private static nint* Table(nint Object) => *(nint**)Object;

    private static int Call(nint Object, int Slot) => ((delegate* unmanaged[Stdcall]<nint, int>)Table(Object)[Slot])(Object);

    private static nint Query(nint Object, Guid Id)
    {
        nint Found = 0;
        int Result = ((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Table(Object)[0])(Object, &Id, &Found);
        return Result == 0 ? Found : 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
    private static int HostQuery(nint This, Guid* Id, nint* Found)
    {
        if (*Id == UnknownId || *Id == ApplicationId)
        {
            *Found = This;
            return 0;
        }

        *Found = 0;
        return unchecked((int)0x80004002);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
    private static uint HostCount(nint This) => 1;

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
    private static int HostName(nint This, char* Name)
    {
        const string Label = "Sequence";
        for (int Index = 0; Index < Label.Length; Index++)
        {
            Name[Index] = Label[Index];
        }

        Name[Label.Length] = '\0';
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
    private static int HostCreate(nint This, Guid* Class, Guid* Interface, nint* Made)
    {
        *Made = 0;
        return unchecked((int)0x80004001);
    }

    private static nint HostContext()
    {
        nint* Methods = (nint*)NativeMemory.Alloc((nuint)(sizeof(nint) * 5));
        Methods[0] = (nint)(delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)&HostQuery;
        Methods[1] = (nint)(delegate* unmanaged[Stdcall]<nint, uint>)&HostCount;
        Methods[2] = (nint)(delegate* unmanaged[Stdcall]<nint, uint>)&HostCount;
        Methods[3] = (nint)(delegate* unmanaged[Stdcall]<nint, char*, int>)&HostName;
        Methods[4] = (nint)(delegate* unmanaged[Stdcall]<nint, Guid*, Guid*, nint*, int>)&HostCreate;
        nint* Object = (nint*)NativeMemory.Alloc((nuint)sizeof(nint));
        *Object = (nint)Methods;
        return (nint)Object;
    }

    public static int Run(string[] Arguments)
    {
        if (Arguments.Length < 5)
        {
            Console.Error.WriteLine("The plugin host needs a plugin, a channel name, a channel count and a sample rate.");
            return 2;
        }

        string Binary = Arguments[1];
        string Name = Arguments[2];
        int Channels = int.Parse(Arguments[3]);
        int Rate = int.Parse(Arguments[4]);
        using MemoryMappedFile Memory = MemoryMappedFile.OpenExisting(Name);
        using MemoryMappedViewAccessor View = Memory.CreateViewAccessor();
        byte* Shared = null;
        View.SafeMemoryMappedViewHandle.AcquirePointer(ref Shared);
        using EventWaitHandle Go = EventWaitHandle.OpenExisting($"{Name}-go");
        using EventWaitHandle Done = EventWaitHandle.OpenExisting($"{Name}-done");
        nint Library = NativeLibrary.Load(Binary);
        if (NativeLibrary.TryGetExport(Library, "InitDll", out nint Initialise))
        {
            ((delegate* unmanaged[Cdecl]<byte>)Initialise)();
        }

        nint Factory = ((delegate* unmanaged[Cdecl]<nint>)NativeLibrary.GetExport(Library, "GetPluginFactory"))();
        if (Factory == 0)
        {
            Console.Error.WriteLine("The plugin has no factory");
            return 3;
        }

        int Classes = Call(Factory, 4);
        Guid Chosen = Guid.Empty;
        for (int Index = 0; Index < Classes; Index++)
        {
            ClassInfo Info;
            if (((delegate* unmanaged[Stdcall]<nint, int, ClassInfo*, int>)Table(Factory)[5])(Factory, Index, &Info) != 0)
            {
                continue;
            }

            string Category = Encoding.ASCII.GetString(Info.Category, 32).TrimEnd('\0');
            if (Category == "Audio Module Class")
            {
                Chosen = Info.Id;
                break;
            }
        }

        if (Chosen == Guid.Empty)
        {
            Console.Error.WriteLine("The plugin has no audio effect inside it");
            return 4;
        }

        nint Component = 0;
        Guid Wanted = ComponentId;
        if (((delegate* unmanaged[Stdcall]<nint, Guid*, Guid*, nint*, int>)Table(Factory)[6])(Factory, &Chosen, &Wanted, &Component) != 0 || Component == 0)
        {
            Console.Error.WriteLine("The plugin's effect wouldn't load");
            return 5;
        }

        if (((delegate* unmanaged[Stdcall]<nint, nint, int>)Table(Component)[3])(Component, HostContext()) != 0)
        {
            Console.Error.WriteLine("The plugin wouldn't initialise");
            return 6;
        }

        nint Processor = Query(Component, ProcessorId);
        if (Processor == 0)
        {
            Console.Error.WriteLine("The plugin doesn't process audio");
            return 7;
        }

        int InputBuses = ((delegate* unmanaged[Stdcall]<nint, int, int, int>)Table(Component)[7])(Component, 0, 0);
        int OutputBuses = ((delegate* unmanaged[Stdcall]<nint, int, int, int>)Table(Component)[7])(Component, 0, 1);
        ulong Arrangement = Channels == 1 ? 1UL : 3UL;
        if (InputBuses > 0)
        {
            ((delegate* unmanaged[Stdcall]<nint, int, int, int, byte, int>)Table(Component)[10])(Component, 0, 0, 0, 1);
        }

        if (OutputBuses > 0)
        {
            ((delegate* unmanaged[Stdcall]<nint, int, int, int, byte, int>)Table(Component)[10])(Component, 0, 1, 0, 1);
        }

        ((delegate* unmanaged[Stdcall]<nint, ulong*, int, ulong*, int, int>)Table(Processor)[3])(Processor, &Arrangement, InputBuses > 0 ? 1 : 0, &Arrangement, OutputBuses > 0 ? 1 : 0);
        Setup Setting = new() { Mode = 0, SampleSize = 0, MaximumBlock = Vst3Bridge.MaximumFrames, Rate = Rate };
        if (((delegate* unmanaged[Stdcall]<nint, Setup*, int>)Table(Processor)[7])(Processor, &Setting) != 0)
        {
            Console.Error.WriteLine("The plugin doesn't work at this sample rate");
            return 8;
        }

        ((delegate* unmanaged[Stdcall]<nint, byte, int>)Table(Component)[11])(Component, 1);
        ((delegate* unmanaged[Stdcall]<nint, byte, int>)Table(Processor)[8])(Processor, 1);
        float** Inputs = stackalloc float*[Channels];
        float** Outputs = stackalloc float*[Channels];
        for (int Channel = 0; Channel < Channels; Channel++)
        {
            Inputs[Channel] = (float*)NativeMemory.AllocZeroed((nuint)(Vst3Bridge.MaximumFrames * sizeof(float)));
            Outputs[Channel] = (float*)NativeMemory.AllocZeroed((nuint)(Vst3Bridge.MaximumFrames * sizeof(float)));
        }

        Buses In = new() { Channels = Channels, Buffers = Inputs };
        Buses Out = new() { Channels = Channels, Buffers = Outputs };
        Done.Set();
        Process Parent = Process.GetProcessById(int.Parse(Name.Split('-')[1]));
        float* Audio = (float*)(Shared + 64);
        while (true)
        {
            if (!Go.WaitOne(1000))
            {
                if (Parent.HasExited)
                {
                    break;
                }

                continue;
            }

            int Frames = *(int*)Shared;
            if (Frames < 0)
            {
                break;
            }

            for (int Frame = 0; Frame < Frames; Frame++)
            {
                for (int Channel = 0; Channel < Channels; Channel++)
                {
                    Inputs[Channel][Frame] = Audio[Frame * Channels + Channel];
                    Outputs[Channel][Frame] = Audio[Frame * Channels + Channel];
                }
            }

            Data Block = new() { Mode = 0, SampleSize = 0, Samples = Frames, Inputs = InputBuses > 0 ? 1 : 0, Outputs = OutputBuses > 0 ? 1 : 0, InputBuses = &In, OutputBuses = &Out };
            ((delegate* unmanaged[Stdcall]<nint, Data*, int>)Table(Processor)[9])(Processor, &Block);
            for (int Frame = 0; Frame < Frames; Frame++)
            {
                for (int Channel = 0; Channel < Channels; Channel++)
                {
                    float Value = Outputs[Channel][Frame];
                    Audio[Frame * Channels + Channel] = float.IsFinite(Value) ? Value : 0;
                }
            }

            Done.Set();
        }

        ((delegate* unmanaged[Stdcall]<nint, byte, int>)Table(Processor)[8])(Processor, 0);
        ((delegate* unmanaged[Stdcall]<nint, byte, int>)Table(Component)[11])(Component, 0);
        Call(Component, 4);
        Call(Processor, 2);
        Call(Component, 2);
        return 0;
    }
}
