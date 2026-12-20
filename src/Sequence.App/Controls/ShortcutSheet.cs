using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Sequence.App.Services;

namespace Sequence.App.Controls;

public sealed class ShortcutSheet : FrameworkElement
{
    private const double Unit = 66;
    private const double Gap = 5;
    private const double Inset = 36;
    public const double SheetWidth = 1760;
    private const double ListTop = Inset + 80 + 6 * (Unit + Gap) + 44;

    private static readonly Brush Paper = Solid(0x1F, 0x1F, 0x22);
    private static readonly Brush Cap = Solid(0x2B, 0x2B, 0x2F);
    private static readonly Brush Edge = Solid(0x3C, 0x3C, 0x43);
    private static readonly Brush Ink = Solid(0xE8, 0xE8, 0xEC);
    private static readonly Brush Muted = Solid(0xA0, 0xA0, 0xA8);
    private static readonly Brush Faint = Solid(0x6A, 0x6A, 0x72);
    private static readonly Typeface Face = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private static readonly Typeface Bold = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly Typeface Mono = new(new FontFamily("Cascadia Mono, Consolas"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

    private static readonly (string Name, Color Tint, string[] Categories)[] Groups =
    [
        ("Playback", Color.FromRgb(0x6C, 0xB8, 0xF0), ["Playback"]),
        ("Editing", Color.FromRgb(0xF0, 0xA3, 0x5C), ["Edit"]),
        ("Trimming", Color.FromRgb(0x7F, 0xD1, 0x8B), ["Trim", "Speed"]),
        ("Timeline and markers", Color.FromRgb(0xB5, 0x8C, 0xF0), ["Timeline", "Markers"]),
        ("Keyframes and view", Color.FromRgb(0x5C, 0xD0, 0xC8), ["Keyframes", "View", "Color", "Effects"]),
        ("Sound", Color.FromRgb(0xF0, 0x7F, 0xB0), ["Audio"]),
        ("Project", Color.FromRgb(0xC8, 0xC8, 0xD0), ["File", "General", "Help", "Plugins"])
    ];

    private static readonly Dictionary<string, string> Short = new()
    {
        ["play"] = "Play / pause", ["pause"] = "Stop", ["play-forward"] = "Play, faster", ["play-backward"] = "Play backwards",
        ["frame-back"] = "Frame back", ["frame-forward"] = "Frame on", ["previous-edit"] = "Previous cut", ["next-edit"] = "Next cut",
        ["start"] = "Go to start", ["end"] = "Go to end", ["add-marker"] = "Add marker", ["snapping"] = "Snapping",
        ["zoom-in"] = "Zoom in", ["zoom-out"] = "Zoom out", ["insert"] = "Insert source", ["overwrite"] = "Overwrite source",
        ["match-frame"] = "Match frame", ["select-forward"] = "Select to end", ["ripple-trim-start"] = "Trim start",
        ["ripple-trim-end"] = "Trim end", ["extend-edit"] = "Roll cut", ["range-in"] = "Mark in",
        ["range-out"] = "Mark out", ["lift"] = "Lift range", ["extract"] = "Extract range", ["previous-keyframe"] = "Previous key",
        ["next-keyframe"] = "Next key", ["delete"] = "Delete", ["deselect"] = "Clear selection", ["replace"] = "Replace",
        ["place-on-top"] = "Place on top", ["freeze"] = "Freeze frame", ["dissolve"] = "Dissolve", ["shortcut-sheet"] = "This sheet"
    };

    private static readonly (string Keys, string Action)[] Mouse =
    [
        ("Drag the ruler", "Scrub, snapping to cuts (Alt: freely)"),
        ("Drag a clip / its edge", "Move it / trim it"),
        ("Shift-drag an edge", "Ripple trim"),
        ("Ctrl-drag an edge", "Roll the cut"),
        ("Ctrl-drag a clip", "Slip what's inside"),
        ("Ctrl+Shift-drag a clip", "Slide between neighbours"),
        ("Ctrl+Alt-drag a clip", "Swap onto another cut"),
        ("Alt-drag a clip", "Move one half of a linked pair"),
        ("Ctrl+wheel", "Zoom the timeline"),
        ("Wheel over track names", "Scroll the tracks"),
        ("Drag in the viewer", "Move; corners resize, round handle rotates"),
        ("1 to 9 (multicam)", "Cut to that angle")
    ];

    private static readonly (string Label, Key Key, double Width)[][] Rows =
    [
        [("Esc", Key.Escape, 1), ("", Key.None, 0.5), ("F1", Key.F1, 1), ("F2", Key.F2, 1), ("F3", Key.F3, 1), ("F4", Key.F4, 1), ("", Key.None, 0.5),
            ("F5", Key.F5, 1), ("F6", Key.F6, 1), ("F7", Key.F7, 1), ("F8", Key.F8, 1), ("", Key.None, 0.5), ("F9", Key.F9, 1), ("F10", Key.F10, 1), ("F11", Key.F11, 1), ("F12", Key.F12, 1)],
        [("`", Key.OemTilde, 1), ("1", Key.D1, 1), ("2", Key.D2, 1), ("3", Key.D3, 1), ("4", Key.D4, 1), ("5", Key.D5, 1), ("6", Key.D6, 1), ("7", Key.D7, 1),
            ("8", Key.D8, 1), ("9", Key.D9, 1), ("0", Key.D0, 1), ("-", Key.OemMinus, 1), ("=", Key.OemPlus, 1), ("Backspace", Key.Back, 2)],
        [("Tab", Key.Tab, 1.5), ("Q", Key.Q, 1), ("W", Key.W, 1), ("E", Key.E, 1), ("R", Key.R, 1), ("T", Key.T, 1), ("Y", Key.Y, 1), ("U", Key.U, 1), ("I", Key.I, 1),
            ("O", Key.O, 1), ("P", Key.P, 1), ("[", Key.OemOpenBrackets, 1), ("]", Key.OemCloseBrackets, 1), ("\\", Key.OemPipe, 1.5)],
        [("Caps", Key.CapsLock, 1.75), ("A", Key.A, 1), ("S", Key.S, 1), ("D", Key.D, 1), ("F", Key.F, 1), ("G", Key.G, 1), ("H", Key.H, 1), ("J", Key.J, 1), ("K", Key.K, 1),
            ("L", Key.L, 1), (";", Key.OemSemicolon, 1), ("'", Key.OemQuotes, 1), ("Enter", Key.Return, 2.25)],
        [("Shift", Key.LeftShift, 2.25), ("Z", Key.Z, 1), ("X", Key.X, 1), ("C", Key.C, 1), ("V", Key.V, 1), ("B", Key.B, 1), ("N", Key.N, 1), ("M", Key.M, 1),
            (",", Key.OemComma, 1), (".", Key.OemPeriod, 1), ("/", Key.OemQuestion, 1), ("Shift", Key.RightShift, 2.75)],
        [("Ctrl", Key.LeftCtrl, 1.5), ("Win", Key.LWin, 1.25), ("Alt", Key.LeftAlt, 1.25), ("Space", Key.Space, 6.25), ("Alt", Key.RightAlt, 1.25), ("Ctrl", Key.RightCtrl, 1.5)]
    ];

    private static readonly (string Label, Key Key, double Column, double Row)[] Navigation =
    [
        ("Ins", Key.Insert, 0, 1), ("Home", Key.Home, 1, 1), ("PgUp", Key.PageUp, 2, 1),
        ("Del", Key.Delete, 0, 2), ("End", Key.End, 1, 2), ("PgDn", Key.PageDown, 2, 2),
        ("↑", Key.Up, 1, 4), ("←", Key.Left, 0, 5), ("↓", Key.Down, 1, 5), ("→", Key.Right, 2, 5)
    ];

    private readonly CommandTable Table;
    private readonly string Layout;

    public ShortcutSheet(CommandTable Table, string Layout)
    {
        this.Table = Table;
        this.Layout = Layout;
        Width = SheetWidth;
        Height = Lists(null) + Inset;
    }

    private double Dip => VisualTreeHelper.GetDpi(this).PixelsPerDip;

    private static Brush Solid(byte Red, byte Green, byte Blue) => Frozen(new SolidColorBrush(Color.FromRgb(Red, Green, Blue)));

    private static Brush Frozen(SolidColorBrush Brush)
    {
        Brush.Freeze();
        return Brush;
    }

    private static Color TintOf(string Category) => Groups.FirstOrDefault(Group => Group.Categories.Contains(Category)).Tint is { A: > 0 } Found ? Found : Color.FromRgb(0xC8, 0xC8, 0xD0);

    private FormattedText Text(string Value, double Size, Brush Brush, Typeface? Typeface = null, double MaxWidth = 0)
    {
        FormattedText Result = new(Value, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Typeface ?? Face, Size, Brush, Dip);
        if (MaxWidth > 0)
        {
            Result.MaxTextWidth = MaxWidth;
            Result.MaxLineCount = 2;
            Result.Trimming = TextTrimming.CharacterEllipsis;
        }

        return Result;
    }

    protected override void OnRender(DrawingContext Context)
    {
        Context.DrawRectangle(Paper, null, new Rect(0, 0, SheetWidth, Height));
        Context.DrawText(Text("Sequence keyboard shortcuts", 28, Ink, Bold), new Point(Inset, Inset - 6));
        Context.DrawText(Text($"{Layout} layout · Edit > Keyboard shortcuts changes any key · Ctrl+Shift+P finds any command by name", 14, Muted), new Point(Inset, Inset + 32));
        double Legend = SheetWidth - Inset;
        foreach ((string Name, Color Tint, _) in Groups.Reverse())
        {
            FormattedText Label = Text(Name, 13, Ink);
            Legend -= Label.Width;
            Context.DrawText(Label, new Point(Legend, Inset + 4));
            Legend -= 18;
            Context.DrawRoundedRectangle(new SolidColorBrush(Tint), null, new Rect(Legend, Inset + 7, 12, 12), 3, 3);
            Legend -= 18;
        }

        Dictionary<Key, EditorCommand> Plain = [];
        foreach (EditorCommand Command in Table.Commands)
        {
            foreach (Chord Binding in Command.Bindings.Where(Binding => Binding.Modifiers == ModifierKeys.None))
            {
                Plain.TryAdd(Binding.Key, Command);
            }
        }

        double Top = Inset + 80;
        for (int Row = 0; Row < Rows.Length; Row++)
        {
            double X = Inset;
            double Y = Top + Row * (Unit + Gap) + (Row > 0 ? 14 : 0);
            foreach ((string Label, Key Key, double Width) in Rows[Row])
            {
                if (Key != Key.None)
                {
                    DrawKey(Context, new Rect(X, Y, Width * Unit + (Width - 1) * Gap, Unit), Label, Key, Plain);
                }

                X += Width * Unit + Width * Gap;
            }
        }

        double NavigationLeft = Inset + 15.5 * (Unit + Gap) + 24;
        foreach ((string Label, Key Key, double Column, double Row) in Navigation)
        {
            DrawKey(Context, new Rect(NavigationLeft + Column * (Unit + Gap), Top + Row * (Unit + Gap) + 14, Unit, Unit), Label, Key, Plain);
        }

        Lists(Context);
    }

    private double Lists(DrawingContext? Context)
    {
        List<(string Name, Color Tint, List<(string Keys, string Action)> Lines)> Panels = [];
        foreach ((string Name, Color Tint, string[] Categories) in Groups)
        {
            List<(string Keys, string Action)> Lines = [.. Table.Commands
                .Where(Command => Categories.Contains(Command.Category) && Command.Bindings.Any(Binding => Binding.Modifiers != ModifierKeys.None))
                .Select(Command => (Command.Bindings.First(Binding => Binding.Modifiers != ModifierKeys.None).ToString(), Command.Name))];
            if (Lines.Count > 0)
            {
                Panels.Add((Name, Tint, Lines));
            }
        }

        Panels.Add(("Mouse", Color.FromRgb(0xE8, 0xD0, 0x6C), [.. Mouse]));
        const int Columns = 4;
        double ColumnWidth = (SheetWidth - 2 * Inset - (Columns - 1) * 28) / Columns;
        double[] Heights = new double[Columns];
        foreach ((string Name, Color Tint, List<(string Keys, string Action)> Lines) in Panels)
        {
            int Column = Array.IndexOf(Heights, Heights.Min());
            double X = Inset + Column * (ColumnWidth + 28);
            double Y = ListTop + Heights[Column];
            Brush Shade = new SolidColorBrush(Tint);
            double KeyWidth = Math.Clamp(Lines.Max(Line => Text(Line.Keys, 11.5, Shade, Mono).Width) + 14, 90, ColumnWidth * 0.55);
            Context?.DrawRoundedRectangle(Shade, null, new Rect(X, Y + 4, 4, 14), 2, 2);
            Context?.DrawText(Text(Name, 15, Ink, Bold), new Point(X + 12, Y));
            Y += 26;
            foreach ((string Keys, string Action) in Lines)
            {
                FormattedText KeyText = Text(Keys, 11.5, Shade, Mono, KeyWidth - 8);
                FormattedText ActionText = Text(Action, 12.5, Ink, Face, ColumnWidth - KeyWidth);
                Context?.DrawText(KeyText, new Point(X, Y));
                Context?.DrawText(ActionText, new Point(X + KeyWidth, Y - 1));
                Y += Math.Max(Math.Max(19, KeyText.Height + 3), ActionText.Height + 3);
            }

            Heights[Column] = Y - ListTop + 18;
        }

        return ListTop + Heights.Max();
    }

    private void DrawKey(DrawingContext Context, Rect Area, string Label, Key Key, Dictionary<Key, EditorCommand> Plain)
    {
        EditorCommand? Command = Plain.GetValueOrDefault(Key);
        bool Angle = Command is null && Key is >= Key.D1 and <= Key.D9;
        Color Tint = Command is null ? Angle ? Color.FromRgb(0x6C, 0xB8, 0xF0) : Colors.Transparent : TintOf(Command.Category);
        Context.DrawRoundedRectangle(Cap, new Pen(Edge, 1), Area, 6, 6);
        if (Tint.A > 0)
        {
            Context.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(44, Tint.R, Tint.G, Tint.B)), new Pen(new SolidColorBrush(Color.FromArgb(150, Tint.R, Tint.G, Tint.B)), 1.2), Area, 6, 6);
        }

        Context.DrawText(Text(Label, 13, Tint.A > 0 ? Ink : Faint, Bold), new Point(Area.X + 7, Area.Y + 4));
        string? Action = Command is not null ? Short.GetValueOrDefault(Command.Id, Command.Name) : Angle ? "Cut to angle" : null;
        if (Action is not null)
        {
            FormattedText Words = Text(Action, 10.5, new SolidColorBrush(Tint), Face, Area.Width - 12);
            Context.DrawText(Words, new Point(Area.X + 7, Area.Bottom - Words.Height - 5));
        }
    }
}
