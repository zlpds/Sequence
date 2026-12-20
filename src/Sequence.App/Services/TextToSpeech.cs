using System.Runtime.InteropServices;

namespace Sequence.App.Services;

public sealed record SpeakingVoice(string Name, string Id)
{
    public override string ToString() => Name;
}

public static class TextToSpeech
{
    private const string OneCore = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Speech_OneCore\Voices";
    private const string Desktop = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Speech\Voices";
    private const int Mono48Khz16Bit = 38;
    private const int CreateForWrite = 3;
    private const int PlainText = 16;

    private static dynamic Create(string Name) => Activator.CreateInstance(Type.GetTypeFromProgID(Name) ?? throw new COMException("Windows speech isn't available on this computer."))!;

    private static IEnumerable<dynamic> Tokens(string Category)
    {
        dynamic Found = Create("SAPI.SpObjectTokenCategory");
        Found.SetId(Category, false);
        dynamic All = Found.EnumerateTokens();
        for (int Index = 0; Index < (int)All.Count; Index++)
        {
            yield return All.Item(Index);
        }
    }

    public static List<SpeakingVoice> Voices()
    {
        List<SpeakingVoice> Result = [];
        foreach (string Category in new[] { OneCore, Desktop })
        {
            try
            {
                foreach (dynamic Token in Tokens(Category))
                {
                    string Name = ((string)Token.GetDescription()).Replace(" Desktop", "").Replace("Microsoft ", "");
                    if (!Result.Any(Voice => Voice.Name == Name))
                    {
                        Result.Add(new SpeakingVoice(Name, (string)Token.Id));
                    }
                }
            }
            catch (COMException)
            {
            }
        }

        return Result;
    }

    public static Task SaveAsync(string Text, SpeakingVoice? Voice, int Rate, string FilePath) => Task.Run(() =>
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        dynamic Speaker = Create("SAPI.SpVoice");
        if (Voice is not null && new[] { OneCore, Desktop }.SelectMany(Tokens).FirstOrDefault(Token => (string)Token.Id == Voice.Id) is { } Chosen)
        {
            Speaker.Voice = Chosen;
        }

        dynamic Format = Create("SAPI.SpAudioFormat");
        Format.Type = Mono48Khz16Bit;
        dynamic Output = Create("SAPI.SpFileStream");
        Output.Format = Format;
        Output.Open(FilePath, CreateForWrite, false);
        try
        {
            Speaker.AudioOutputStream = Output;
            Speaker.Rate = Math.Clamp(Rate, -10, 10);
            Speaker.Speak(Text, PlainText);
        }
        finally
        {
            Output.Close();
        }
    });
}
