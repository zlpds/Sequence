using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Documents;

namespace Sequence.App;

public enum PromptChoice
{
    Cancel,
    Primary,
    Secondary
}

public partial class PromptWindow : Window
{
    private static readonly Regex Markup = new(@"\*\*(.+?)\*\*|\[([^\]]+)\]\((https?://[^)\s]+)\)|(https?://[^\s)]+)", RegexOptions.Compiled);
    private PromptChoice Choice = PromptChoice.Cancel;

    private PromptWindow(string Heading, string Message, string Primary, string? Secondary, string? Cancel)
    {
        InitializeComponent();
        this.Heading.Text = Heading;
        this.Message.Inlines.AddRange(Format(Message));
        this.Message.Visibility = string.IsNullOrEmpty(Message) ? Visibility.Collapsed : Visibility.Visible;
        PrimaryButton.Content = Primary;
        SecondaryButton.Content = Secondary;
        SecondaryButton.Visibility = Secondary is null ? Visibility.Collapsed : Visibility.Visible;
        CancelButton.Content = Cancel;
        CancelButton.Visibility = Cancel is null ? Visibility.Collapsed : Visibility.Visible;
    }

    public static PromptChoice Ask(Window Owner, string Heading, string Message, string Primary, string? Secondary = null, string? Cancel = "Cancel")
    {
        PromptWindow Prompt = new(Heading, Message, Primary, Secondary, Cancel) { Owner = Owner };
        Prompt.ShowDialog();
        return Prompt.Choice;
    }

    public static string? AskText(Window Owner, string Heading, string Message, string Initial, string Primary, bool Multiline = false)
    {
        PromptWindow Prompt = new(Heading, Message, Primary, null, "Cancel") { Owner = Owner };
        Prompt.Answer.Text = Initial;
        Prompt.Answer.Visibility = Visibility.Visible;
        if (Multiline)
        {
            Prompt.Answer.AcceptsReturn = true;
            Prompt.Answer.TextWrapping = TextWrapping.Wrap;
            Prompt.Answer.Height = 96;
            Prompt.Answer.VerticalContentAlignment = VerticalAlignment.Top;
        }

        Prompt.Loaded += (_, _) =>
        {
            Prompt.Answer.Focus();
            Prompt.Answer.SelectAll();
        };
        Prompt.ShowDialog();
        return Prompt.Choice == PromptChoice.Primary ? Prompt.Answer.Text.Trim() : null;
    }

    internal static List<Inline> Format(string Text)
    {
        List<Inline> Result = [];
        int Position = 0;
        foreach (Match Found in Markup.Matches(Text))
        {
            Result.Add(new Run(Text[Position..Found.Index]));
            if (Found.Groups[1].Success)
            {
                Result.Add(new Bold(new Run(Found.Groups[1].Value)));
            }
            else if (!Uri.TryCreate(Found.Groups[3].Success ? Found.Groups[3].Value : Found.Groups[4].Value, UriKind.Absolute, out Uri? Url))
            {
                Result.Add(new Run(Found.Value));
            }
            else
            {
                Hyperlink Link = new(new Run(Found.Groups[2].Success ? Found.Groups[2].Value : Found.Value)) { NavigateUri = Url };
                Link.SetResourceReference(TextElement.ForegroundProperty, "AccentBrush");
                Link.RequestNavigate += (_, Event) => MainWindow.OpenUrl(Event.Uri.AbsoluteUri);
                Result.Add(Link);
            }

            Position = Found.Index + Found.Length;
        }

        Result.Add(new Run(Text[Position..]));
        return Result;
    }

    private void PrimaryClick(object Sender, RoutedEventArgs Event)
    {
        Choice = PromptChoice.Primary;
        Close();
    }

    private void SecondaryClick(object Sender, RoutedEventArgs Event)
    {
        Choice = PromptChoice.Secondary;
        Close();
    }
}
