using System.Windows;
using System.Windows.Controls;
using Sequence.App.Models;
using Sequence.App.Services;
using Sequence.App.ViewModels;

namespace Sequence.App;

public partial class TemplateWindow : Window
{
    public sealed class Field(TemplateField Source) : ObservableObject
    {
        public Guid ClipId { get; } = Source.ClipId;
        public string Label { get; } = Source.Label;
        public string Text { get; set; } = Source.Text;
    }

    private readonly MainViewModel ViewModel;

    public TemplateWindow(MainViewModel ViewModel)
    {
        InitializeComponent();
        this.ViewModel = ViewModel;
        Choices.ItemsSource = Templates.All();
        Choices.SelectedIndex = 0;
    }

    private void ChoiceChanged(object Sender, SelectionChangedEventArgs Event)
    {
        List<Field> Shown = Choices.SelectedItem is ProjectState Template ? Templates.Fields(Template).Select(Item => new Field(Item)).ToList() : [];
        Fields.ItemsSource = Shown;
        NoFields.Visibility = Shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void InsertClick(object Sender, RoutedEventArgs Event)
    {
        if (Choices.SelectedItem is ProjectState Template)
        {
            ViewModel.InsertTemplate(Template, ((IEnumerable<Field>)Fields.ItemsSource).ToDictionary(Item => Item.ClipId, Item => Item.Text));
            DialogResult = true;
        }
    }
}
