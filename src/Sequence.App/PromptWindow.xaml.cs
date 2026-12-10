using System.Windows;

namespace Sequence.App;

public enum PromptChoice
{
    Cancel,
    Primary,
    Secondary
}

public partial class PromptWindow : Window
{
    private PromptChoice Choice = PromptChoice.Cancel;

    private PromptWindow(string Heading, string Message, string Primary, string? Secondary, string? Cancel)
    {
        InitializeComponent();
        this.Heading.Text = Heading;
        this.Message.Text = Message;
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
