using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Vortice.D3DCompiler;

namespace Sequence.App.Engine;

internal static class ShaderCache
{
    private static readonly ConcurrentDictionary<string, Lazy<byte[]>> Compiled = new();
    private static readonly string Folder = Path.Combine(Config.DataFolder, "Shaders");

    public static byte[] Compile(string Source, string Entry, string Name, string Profile)
    {
        string Key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{Profile}|{Entry}|{Source}")));
        return Compiled.GetOrAdd(Key, _ => new Lazy<byte[]>(() => Load(Key) ?? Store(Key, Compiler.Compile(Source, Entry, Name, Profile).ToArray()))).Value;
    }

    private static byte[]? Load(string Key)
    {
        try
        {
            string FilePath = Path.Combine(Folder, $"{Key}.cso");
            return File.Exists(FilePath) ? File.ReadAllBytes(FilePath) : null;
        }
        catch (Exception Error) when (Error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static byte[] Store(string Key, byte[] Code)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            string Partial = Path.Combine(Folder, $"{Key}.{Environment.ProcessId}.tmp");
            File.WriteAllBytes(Partial, Code);
            File.Move(Partial, Path.Combine(Folder, $"{Key}.cso"), true);
        }
        catch (Exception Error) when (Error is IOException or UnauthorizedAccessException)
        {
        }

        return Code;
    }
}
