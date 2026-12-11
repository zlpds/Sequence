using System.Text.Json;
using System.Windows.Input;

namespace Sequence.App.Services;

public readonly record struct Chord(Key Key, ModifierKeys Modifiers)
{
    public override string ToString()
    {
        List<string> Parts = [];
        if (Modifiers.HasFlag(ModifierKeys.Control))
        {
            Parts.Add("Ctrl");
        }

        if (Modifiers.HasFlag(ModifierKeys.Shift))
        {
            Parts.Add("Shift");
        }

        if (Modifiers.HasFlag(ModifierKeys.Alt))
        {
            Parts.Add("Alt");
        }

        Parts.Add(KeyName(Key));
        return string.Join('+', Parts);
    }

    public static Chord? Parse(string Text)
    {
        ModifierKeys Modifiers = ModifierKeys.None;
        string[] Parts = Text.Split('+', StringSplitOptions.TrimEntries);
        foreach (string Part in Parts[..^1])
        {
            Modifiers |= Part switch
            {
                "Ctrl" => ModifierKeys.Control,
                "Shift" => ModifierKeys.Shift,
                "Alt" => ModifierKeys.Alt,
                _ => ModifierKeys.None
            };
        }

        string Name = Parts[^1];
        foreach ((Key Known, string KnownName) in Names)
        {
            if (KnownName == Name)
            {
                return new Chord(Known, Modifiers);
            }
        }

        return Name.Length > 0 && !char.IsDigit(Name[0]) && Enum.TryParse(Name, true, out Key Parsed) ? new Chord(Parsed, Modifiers) : null;
    }

    public static Chord From(KeyEventArgs Event) => new(Event.Key == Key.System ? Event.SystemKey : Event.Key, Keyboard.Modifiers & ~ModifierKeys.Windows);

    private static string KeyName(Key Key) => Names.TryGetValue(Key, out string? Name) ? Name : Key.ToString();

    private static readonly Dictionary<Key, string> Names = new()
    {
        [Key.OemPlus] = "=",
        [Key.OemMinus] = "-",
        [Key.OemComma] = ",",
        [Key.OemPeriod] = ".",
        [Key.OemOpenBrackets] = "[",
        [Key.OemCloseBrackets] = "]",
        [Key.OemQuestion] = "/",
        [Key.OemSemicolon] = ";",
        [Key.OemQuotes] = "'",
        [Key.OemPipe] = "\\",
        [Key.Back] = "Backspace",
        [Key.Delete] = "Del",
        [Key.Return] = "Enter",
        [Key.Escape] = "Esc",
        [Key.Next] = "PageDown",
        [Key.Prior] = "PageUp",
        [Key.D0] = "0",
        [Key.D1] = "1",
        [Key.D2] = "2",
        [Key.D3] = "3",
        [Key.D4] = "4",
        [Key.D5] = "5",
        [Key.D6] = "6",
        [Key.D7] = "7",
        [Key.D8] = "8",
        [Key.D9] = "9"
    };
}

public sealed class EditorCommand
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Category { get; init; }
    public required Action Run { get; init; }
    public Func<bool>? CanRun { get; init; }
    public bool Anywhere { get; init; }
    public string[] Keys { get; init; } = [];
    public Dictionary<string, string[]> Presets { get; init; } = [];
    public List<Chord> Bindings { get; } = [];
    public string Shortcut => string.Join(", ", Bindings);
}

public sealed class CommandTable
{
    public static readonly IReadOnlyList<string> PresetNames = ["Sequence", "Premiere Pro", "DaVinci Resolve"];

    private sealed class Saved
    {
        public string Preset { get; set; } = "Sequence";
        public Dictionary<string, string[]> Bindings { get; set; } = [];
    }

    private readonly string FilePath;
    private Saved State = new();

    public CommandTable(IEnumerable<EditorCommand> Commands, string? DataFolder = null)
    {
        this.Commands = Commands.ToList();
        FilePath = Path.Combine(DataFolder ?? Config.DataFolder, "shortcuts.json");
        try
        {
            if (File.Exists(FilePath))
            {
                State = JsonSerializer.Deserialize<Saved>(File.ReadAllText(FilePath)) ?? new();
            }
        }
        catch (Exception Error) when (Error is IOException or UnauthorizedAccessException or JsonException)
        {
        }

        Apply();
    }

    public event Action? Changed;

    public IReadOnlyList<EditorCommand> Commands { get; }

    public string Preset => State.Preset;

    public EditorCommand? Find(string Id) => Commands.FirstOrDefault(Command => Command.Id == Id);

    public EditorCommand? Owner(Chord Chord) => Commands.FirstOrDefault(Command => Command.Bindings.Contains(Chord));

    public bool TryRun(Chord Chord, bool Editing)
    {
        EditorCommand? Command = Owner(Chord);
        if (Command is null || !Editing && !Command.Anywhere || Command.CanRun?.Invoke() == false)
        {
            return false;
        }

        Command.Run();
        return true;
    }

    public EditorCommand? Bind(EditorCommand Command, Chord Chord)
    {
        EditorCommand? Previous = Owner(Chord);
        if (Previous is not null && Previous != Command)
        {
            Previous.Bindings.Remove(Chord);
            State.Bindings[Previous.Id] = Previous.Bindings.Select(Item => Item.ToString()).ToArray();
        }

        Command.Bindings.Clear();
        Command.Bindings.Add(Chord);
        State.Bindings[Command.Id] = [Chord.ToString()];
        Save();
        return Previous == Command ? null : Previous;
    }

    public void Clear(EditorCommand Command)
    {
        Command.Bindings.Clear();
        State.Bindings[Command.Id] = [];
        Save();
    }

    public void UsePreset(string Preset)
    {
        State = new Saved { Preset = PresetNames.Contains(Preset) ? Preset : "Sequence" };
        Apply();
        Save();
    }

    private void Apply()
    {
        foreach (EditorCommand Command in Commands)
        {
            Command.Bindings.Clear();
            string[] Keys = State.Bindings.TryGetValue(Command.Id, out string[]? Custom) ? Custom
                : Command.Presets.TryGetValue(State.Preset, out string[]? FromPreset) ? FromPreset
                : Command.Keys;
            Command.Bindings.AddRange(Keys.Select(Chord.Parse).OfType<Chord>());
        }

        Changed?.Invoke();
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(State));
        }
        catch (Exception Error) when (Error is IOException or UnauthorizedAccessException)
        {
        }

        Changed?.Invoke();
    }
}
