using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Sequence.App.ViewModels;

namespace Sequence.App.Controls;

public sealed class KeyframeButton : Button
{
    private MainViewModel? Owner;
    private KeyMark? Shown;

    public KeyframeButton()
    {
        AutomationProperties.SetName(this, "Keyframe");
        Loaded += (_, _) => Attach();
        Unloaded += (_, _) => Detach();
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs Event)
    {
        base.OnPropertyChanged(Event);
        if (Event.Property == TagProperty)
        {
            Update();
        }
    }

    private void Attach()
    {
        Detach();
        for (DependencyObject? Node = this; Node is not null && Owner is null; Node = VisualTreeHelper.GetParent(Node))
        {
            Owner = (Node as FrameworkElement)?.DataContext as MainViewModel;
        }

        if (Owner is null)
        {
            return;
        }

        Owner.PropertyChanged += Changed;
        Owner.Animated.PropertyChanged += Changed;
        Shown = null;
        Update();
    }

    private void Detach()
    {
        if (Owner is not null)
        {
            Owner.PropertyChanged -= Changed;
            Owner.Animated.PropertyChanged -= Changed;
            Owner = null;
        }
    }

    private void Changed(object? Sender, PropertyChangedEventArgs Event)
    {
        if (Sender is AnimatedValues || Event.PropertyName is nameof(MainViewModel.SelectedAnimation) or nameof(MainViewModel.SelectedClip) or nameof(MainViewModel.TimelineVersion))
        {
            Update();
        }
    }

    private void Update()
    {
        KeyMark Mark = Owner is not null && Tag is string Property ? Owner.KeyMarkOf(Property) : KeyMark.None;
        if (Mark == Shown)
        {
            return;
        }

        Shown = Mark;
        Content = Mark == KeyMark.OnKey ? "◆" : "◇";
        SetResourceReference(ForegroundProperty, Mark == KeyMark.None ? "TextMutedBrush" : "AccentBrush");
        ToolTip = Mark switch
        {
            KeyMark.OnKey => "Remove the keyframe at the playhead",
            KeyMark.Animated => "Add a keyframe at the playhead. While a setting is animated, changing it adds or updates a keyframe.",
            _ => "Animate this setting: adds its first keyframe at the playhead. Then move the playhead and change the value."
        };
    }
}
