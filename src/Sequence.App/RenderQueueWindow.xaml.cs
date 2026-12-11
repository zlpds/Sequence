using System.Collections.Specialized;
using System.Diagnostics;
using System.Windows;
using Sequence.App.Services;

namespace Sequence.App;

public partial class RenderQueueWindow : Window
{
    private readonly RenderQueue Queue;

    public RenderQueueWindow(RenderQueue Queue)
    {
        InitializeComponent();
        this.Queue = Queue;
        List.ItemsSource = Queue.Jobs;
        UpdateEmpty(null, null);
        Queue.Jobs.CollectionChanged += UpdateEmpty;
        Closed += (_, _) => Queue.Jobs.CollectionChanged -= UpdateEmpty;
    }

    private void UpdateEmpty(object? Sender, NotifyCollectionChangedEventArgs? Event) => Empty.Visibility = Queue.Jobs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    private static RenderJob Job(object Sender) => (RenderJob)((FrameworkElement)Sender).DataContext;

    private void PauseClick(object Sender, RoutedEventArgs Event) => Queue.Pause(Job(Sender));

    private void ResumeClick(object Sender, RoutedEventArgs Event) => Queue.Resume(Job(Sender));

    private void CancelClick(object Sender, RoutedEventArgs Event) => Queue.Cancel(Job(Sender));

    private void RemoveClick(object Sender, RoutedEventArgs Event) => Queue.Remove(Job(Sender));

    private void ClearClick(object Sender, RoutedEventArgs Event) => Queue.ClearFinished();

    private void ShowClick(object Sender, RoutedEventArgs Event)
    {
        if (File.Exists(Job(Sender).OutputPath))
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{Job(Sender).OutputPath}\"") { UseShellExecute = true });
        }
    }
}
