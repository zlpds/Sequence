using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Sequence.App.Models;
using Sequence.App.ViewModels;

namespace Sequence.App.Controls;

public partial class InspectorPanel : UserControl
{
    public InspectorPanel()
    {
        InitializeComponent();
    }

    private MainViewModel ViewModel => (MainViewModel)DataContext;

    private void StyleTabVisibleChanged(object Sender, DependencyPropertyChangedEventArgs Event)
    {
        if (!ViewModel.HasStyleTab && StyleTab.IsChecked == true)
        {
            ClipTab.IsChecked = true;
        }
    }

    private void AddKeyframeClick(object Sender, RoutedEventArgs Event) => ViewModel.AddKeyframe();

    private void RemoveKeyframeClick(object Sender, RoutedEventArgs Event) => ViewModel.RemoveKeyframe();

    private void ClearKeyframesClick(object Sender, RoutedEventArgs Event) => ViewModel.ClearKeyframes();

    private void NextKeyframeClick(object Sender, RoutedEventArgs Event) => ViewModel.JumpToKeyframe(1);

    private void PreviousKeyframeClick(object Sender, RoutedEventArgs Event) => ViewModel.JumpToKeyframe(-1);

    private void ResetFramingClick(object Sender, RoutedEventArgs Event) => ViewModel.ResetFocal();

    private void ChangeFormatClick(object Sender, RoutedEventArgs Event) => ((MainWindow)Window.GetWindow(this)).ShowFormatDialog();

    private void ProjectSettingsClick(object Sender, RoutedEventArgs Event) => ((MainWindow)Window.GetWindow(this)).ShowProjectSettings(false);

    private static string Property(object Sender) => (string)((FrameworkElement)Sender).Tag;

    private static string? RowProperty(object Sender)
    {
        DependencyObject? Node = (Sender as MenuItem)?.Parent is ContextMenu Menu ? Menu.PlacementTarget : null;
        while (Node is not null)
        {
            if (Node is FrameworkElement { Tag: string Name })
            {
                return Name;
            }

            Node = System.Windows.Media.VisualTreeHelper.GetParent(Node);
        }

        return null;
    }

    private void KeyframeToggleClick(object Sender, RoutedEventArgs Event) => ViewModel.ToggleKeyframe(Property(Sender));

    private void FieldResetClick(object Sender, RoutedEventArgs Event)
    {
        if (RowProperty(Sender) is { } Name)
        {
            ViewModel.ResetProperty(Name);
        }
    }

    private void FieldExpressionClick(object Sender, RoutedEventArgs Event)
    {
        if (RowProperty(Sender) is { } Name)
        {
            ViewModel.AddExpression(Name);
        }
    }

    private void RemoveExpressionClick(object Sender, RoutedEventArgs Event) => ViewModel.RemoveExpression(Tagged<string>(Sender));

    private void GraphEditorClick(object Sender, RoutedEventArgs Event) => ((MainWindow)Window.GetWindow(this)).ShowGraphEditor();

    private void SavePresetClick(object Sender, RoutedEventArgs Event)
    {
        Microsoft.Win32.SaveFileDialog Dialog = new() { Filter = "Animation preset (*.json)|*.json", InitialDirectory = MainViewModel.PresetDirectory(), FileName = "My animation", Title = "Save animation preset" };
        if (Dialog.ShowDialog(Window.GetWindow(this)) == true)
        {
            ViewModel.SaveAnimationPreset(Dialog.FileName);
        }
    }

    private void PresetsClick(object Sender, RoutedEventArgs Event)
    {
        PresetMenu.Items.Clear();
        foreach (string Name in ViewModel.AnimationPresets)
        {
            MenuItem Item = new() { Header = Name };
            Item.Click += (_, _) => ViewModel.ApplyAnimationPreset(Name);
            PresetMenu.Items.Add(Item);
        }

        if (PresetMenu.Items.Count == 0)
        {
            PresetMenu.Items.Add(new MenuItem { Header = "No presets saved yet", IsEnabled = false });
        }

        PresetMenu.PlacementTarget = (Button)Sender;
        PresetMenu.IsOpen = true;
    }

    private void FieldClearClick(object Sender, RoutedEventArgs Event)
    {
        if (RowProperty(Sender) is { } Name)
        {
            ViewModel.ClearAnimation(Name);
        }
    }

    private void NumberKeyDown(object Sender, KeyEventArgs Event)
    {
        if (Event.Key == Key.Enter)
        {
            Commit((TextBox)Sender);
            Keyboard.ClearFocus();
            Event.Handled = true;
        }
    }

    private void NumberLostFocus(object Sender, KeyboardFocusChangedEventArgs Event) => Commit((TextBox)Sender);

    private void Commit(TextBox Box)
    {
        string Name = (string)Box.Tag;
        string Text = Box.Text.Trim();
        if (!ViewModel.ApplyExpression(Name, Text) && Number(Text) is { } Value)
        {
            bool Percent = Text.Contains('%');
            ViewModel.BeginGesture();
            ViewModel.Animated[Name] = Percent ? Value / 100 : Value;
            ViewModel.EndGesture();
        }

        Box.GetBindingExpression(TextBox.TextProperty)?.UpdateTarget();
    }

    private static double? Number(string Text)
    {
        string Digits = new([.. Text.TakeWhile(Character => char.IsDigit(Character) || Character is '.' or '-' or ',')]);
        return double.TryParse(Digits.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double Value) ? Value : null;
    }

    private void SpeedKeyDown(object Sender, KeyEventArgs Event)
    {
        if (Event.Key == Key.Enter)
        {
            CommitSpeed();
            Keyboard.ClearFocus();
            Event.Handled = true;
        }
    }

    private void SpeedLostFocus(object Sender, KeyboardFocusChangedEventArgs Event) => CommitSpeed();

    private void CommitSpeed()
    {
        if (Number(SpeedBox.Text) is { } Percent && Percent > 0 && ViewModel.SelectedClip is { } Clip && Math.Abs(Clip.Speed - Percent / 100) > 0.0001)
        {
            ViewModel.SetSpeed(Percent / 100);
        }

        SpeedBox.GetBindingExpression(TextBox.TextProperty)?.UpdateTarget();
    }

    private void SpeedPresetClick(object Sender, RoutedEventArgs Event) => ViewModel.SetSpeed(double.Parse(Property(Sender), CultureInfo.InvariantCulture));

    private void FreezeClick(object Sender, RoutedEventArgs Event) => ViewModel.AddFreezeFrame();

    private void KeyframeSelectionChanged(object Sender, SelectionChangedEventArgs Event)
    {
        ViewModel.SelectedKeyframes.Clear();
        foreach (PropertyKeyframe Key in KeyframeList.SelectedItems.OfType<PropertyKeyframe>())
        {
            ViewModel.SelectedKeyframes.Add(Key);
        }
    }

    private void KeyframeListDoubleClick(object Sender, MouseButtonEventArgs Event)
    {
        if (KeyframeList.SelectedItem is PropertyKeyframe Key && ViewModel.SelectedClip is { } Clip)
        {
            ViewModel.PlayheadSeconds = Clip.Start + Key.Time;
        }
    }

    private void KeyframeCopyClick(object Sender, RoutedEventArgs Event)
    {
        ViewModel.CopyKeyframes();
        PasteOnto.Items.Clear();
        foreach (string Name in MainViewModel.AnimatableProperties)
        {
            MenuItem Item = new() { Header = $"Paste onto {MainViewModel.Label(Name)}", Tag = Name };
            Item.Click += (_, _) => ViewModel.PasteKeyframes(Name);
            PasteOnto.Items.Add(Item);
        }
    }

    private void KeyframePasteClick(object Sender, RoutedEventArgs Event) => ViewModel.PasteKeyframes();

    private void KeyframeReverseClick(object Sender, RoutedEventArgs Event) => ViewModel.TransformKeyframes(1, 0, true);

    private void KeyframeScaleClick(object Sender, RoutedEventArgs Event) => ViewModel.TransformKeyframes(double.Parse(Property(Sender), CultureInfo.InvariantCulture), 0, false);

    private void KeyframeOffsetClick(object Sender, RoutedEventArgs Event) => ViewModel.TransformKeyframes(1, int.Parse(Property(Sender), CultureInfo.InvariantCulture) * ViewModel.FrameSeconds, false);

    private void KeyframeDeleteClick(object Sender, RoutedEventArgs Event) => ViewModel.DeleteKeyframes();

    private void ColorClick(object Sender, RoutedEventArgs Event)
    {
        if (ViewModel.SelectedClip is { } Clip)
        {
            ViewModel.Checkpoint(() => Clip.TextColor = (string)((FrameworkElement)Sender).Tag);
        }
    }

    private void TextSwatchClick(object Sender, RoutedEventArgs Event)
    {
        if (ViewModel.SelectedClip is { } Clip && ItemsControl.ItemsControlFromItemContainer(System.Windows.Media.VisualTreeHelper.GetParent((DependencyObject)Sender)) is { Tag: string Property })
        {
            ViewModel.Checkpoint(() => typeof(TimelineClip).GetProperty(Property)!.SetValue(Clip, (string)((FrameworkElement)Sender).Tag));
        }
    }

    private void BackgroundColorClick(object Sender, RoutedEventArgs Event)
    {
        if (ViewModel.SelectedClip is { } Clip)
        {
            ViewModel.Checkpoint(() => Clip.TextBackgroundColor = (string)((FrameworkElement)Sender).Tag);
        }
    }

    private static T Tagged<T>(object Sender) => (T)((FrameworkElement)Sender).Tag;

    private void OpenMenuClick(object Sender, RoutedEventArgs Event)
    {
        Button Opener = (Button)Sender;
        Opener.ContextMenu.PlacementTarget = Opener;
        Opener.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        Opener.ContextMenu.IsOpen = true;
    }

    private void AddEffectMenuClick(object Sender, RoutedEventArgs Event)
    {
        ContextMenu Menu = ((Button)Sender).ContextMenu;
        Menu.Items.Clear();
        foreach (IGrouping<string, EffectDefinition> Group in ViewModel.EffectChoices.GroupBy(Definition => Definition.Group))
        {
            ItemsControl Parent = Menu;
            if (Group.Key.Length > 0)
            {
                MenuItem Heading = new() { Header = Group.Key };
                Menu.Items.Add(Heading);
                Parent = Heading;
            }

            foreach (EffectDefinition Definition in Group)
            {
                MenuItem Item = new() { Header = Definition.Name, ToolTip = Definition.Description, Tag = Definition.Kind };
                Item.Click += (_, _) => ViewModel.AddEffect(Definition.Kind);
                Parent.Items.Add(Item);
            }
        }

        OpenMenuClick(Sender, Event);
    }

    private void RemoveEffectClick(object Sender, RoutedEventArgs Event) => ViewModel.RemoveEffect(Tagged<ClipEffect>(Sender));

    private void EffectUpClick(object Sender, RoutedEventArgs Event) => ViewModel.MoveEffect(Tagged<ClipEffect>(Sender), -1);

    private void EffectDownClick(object Sender, RoutedEventArgs Event) => ViewModel.MoveEffect(Tagged<ClipEffect>(Sender), 1);

    private void ChooseLutClick(object Sender, RoutedEventArgs Event)
    {
        Microsoft.Win32.OpenFileDialog Dialog = new() { Filter = "3D LUT (*.cube)|*.cube", Title = "Choose a LUT" };
        if (Dialog.ShowDialog(Window.GetWindow(this)) == true)
        {
            ViewModel.SetLut(Tagged<ClipEffect>(Sender), Dialog.FileName);
        }
    }

    private void ChoosePluginClick(object Sender, RoutedEventArgs Event)
    {
        Button Opener = (Button)Sender;
        ClipEffect Effect = Tagged<ClipEffect>(Sender);
        ContextMenu Menu = Opener.ContextMenu;
        Menu.Items.Clear();
        foreach (string PluginPath in Services.Vst3Plugins.Installed())
        {
            MenuItem Item = new() { Header = System.IO.Path.GetFileNameWithoutExtension(PluginPath) };
            Item.Click += (_, _) => ViewModel.SetPlugin(Effect, PluginPath);
            Menu.Items.Add(Item);
        }

        MenuItem Browse = new() { Header = "Browse…" };
        Browse.Click += (_, _) =>
        {
            Microsoft.Win32.OpenFileDialog Dialog = new() { Filter = "VST3 plugin (*.vst3)|*.vst3", Title = "Choose a VST3 effect" };
            if (Dialog.ShowDialog(Window.GetWindow(this)) == true)
            {
                ViewModel.SetPlugin(Effect, Dialog.FileName);
            }
        };
        Menu.Items.Add(Browse);
        Menu.PlacementTarget = Opener;
        Menu.IsOpen = true;
    }

    private void SaveLutClick(object Sender, RoutedEventArgs Event)
    {
        Microsoft.Win32.SaveFileDialog Dialog = new() { Filter = "3D LUT (*.cube)|*.cube", FileName = $"{ViewModel.SelectedClip?.Name ?? "Grade"}.cube", Title = "Save grade as LUT" };
        if (Dialog.ShowDialog(Window.GetWindow(this)) == true)
        {
            ViewModel.SaveLut(Tagged<ClipEffect>(Sender), Dialog.FileName);
        }
    }

    private async void MatchLoudnessClick(object Sender, RoutedEventArgs Event) => await ViewModel.MatchLoudnessAsync();

    private void ShareEffectClick(object Sender, RoutedEventArgs Event) => ViewModel.ShareEffect(Tagged<ClipEffect>(Sender));

    private void UnlinkEffectClick(object Sender, RoutedEventArgs Event) => ViewModel.UnlinkEffect(Tagged<ClipEffect>(Sender));

    private void SaveEffectPresetClick(object Sender, RoutedEventArgs Event)
    {
        Microsoft.Win32.SaveFileDialog Dialog = new() { Filter = "Effect preset (*.json)|*.json", InitialDirectory = MainViewModel.EffectPresetDirectory(), FileName = "My look", Title = "Save effects as a preset" };
        if (Dialog.ShowDialog(Window.GetWindow(this)) == true)
        {
            ViewModel.SaveEffectPreset(Dialog.FileName);
        }
    }

    private void EffectPresetsClick(object Sender, RoutedEventArgs Event)
    {
        EffectPresetMenu.Items.Clear();
        foreach (string Name in ViewModel.EffectPresets)
        {
            MenuItem Item = new() { Header = Name };
            Item.Click += (_, _) => ViewModel.ApplyEffectPreset(Name);
            EffectPresetMenu.Items.Add(Item);
        }

        if (EffectPresetMenu.Items.Count == 0)
        {
            EffectPresetMenu.Items.Add(new MenuItem { Header = "No effect presets saved yet", IsEnabled = false });
        }

        EffectPresetMenu.PlacementTarget = (Button)Sender;
        EffectPresetMenu.IsOpen = true;
    }

    private void AddMaskClick(object Sender, RoutedEventArgs Event) => ViewModel.AddMask(Enum.Parse<ShapeKind>(Tagged<string>(Sender)));

    private void AddModelMaskClick(object Sender, RoutedEventArgs Event)
    {
        if (ViewModel.MaskModelChoices.Count == 1)
        {
            ViewModel.AddModelMask(ViewModel.MaskModelChoices[0].Id);
            return;
        }

        ContextMenu Menu = ((Button)Sender).ContextMenu;
        Menu.Items.Clear();
        foreach (Sequence.PluginSdk.IMaskModel Model in ViewModel.MaskModelChoices)
        {
            MenuItem Item = new() { Header = Model.DisplayName, ToolTip = Model.Description };
            Item.Click += (_, _) => ViewModel.AddModelMask(Model.Id);
            Menu.Items.Add(Item);
        }

        OpenMenuClick(Sender, Event);
    }

    private void PickSubjectClick(object Sender, RoutedEventArgs Event) => ViewModel.PickSubject(Tagged<ClipMask>(Sender));

    private async void AnalyseMaskClick(object Sender, RoutedEventArgs Event) => await ViewModel.AnalyseMaskAsync(Tagged<ClipMask>(Sender));

    private void ApplyStillClick(object Sender, RoutedEventArgs Event) => ViewModel.ApplyStill(Tagged<GradeStill>(Sender));

    private async void MatchStillClick(object Sender, RoutedEventArgs Event) => await ViewModel.MatchStillAsync(Tagged<GradeStill>(Sender));

    private void CompareStillClick(object Sender, RoutedEventArgs Event) => ViewModel.CompareStill(Tagged<GradeStill>(Sender));

    private void DeleteStillClick(object Sender, RoutedEventArgs Event) => ViewModel.DeleteStill(Tagged<GradeStill>(Sender));

    private void CommandClick(object Sender, RoutedEventArgs Event)
    {
        if (Sender is FrameworkElement { Tag: string Id } && Window.GetWindow(this) is MainWindow Main && Main.Commands.Find(Id) is { } Command)
        {
            Command.Run();
        }
    }

    private void RemoveMaskClick(object Sender, RoutedEventArgs Event) => ViewModel.RemoveMask(Tagged<ClipMask>(Sender));

    private void KeyMaskClick(object Sender, RoutedEventArgs Event) => ViewModel.KeyMaskPath(Tagged<ClipMask>(Sender));

    private async void TrackMaskClick(object Sender, RoutedEventArgs Event) => await ViewModel.TrackMaskAsync(Tagged<ClipMask>(Sender));

    private async void StabilizeClick(object Sender, RoutedEventArgs Event) => await ViewModel.StabilizeAsync();

    private async void DeflickerClick(object Sender, RoutedEventArgs Event) => await ViewModel.DeflickerAsync();

    private void ShapeFillClick(object Sender, RoutedEventArgs Event) => ViewModel.SetShape(Style => Style.Fill = Tagged<string>(Sender));

    private void ShapeStrokeClick(object Sender, RoutedEventArgs Event) => ViewModel.SetShape(Style =>
    {
        Style.Stroke = Tagged<string>(Sender);
        Style.StrokeWidth = Math.Max(Style.StrokeWidth, 4);
    });

    private void AddShapePathClick(object Sender, RoutedEventArgs Event) => ViewModel.AddShapePath(Enum.Parse<ShapeKind>(Tagged<string>(Sender)));

    private void RemoveShapePathClick(object Sender, RoutedEventArgs Event) => ViewModel.RemoveShapePath(Tagged<ShapePath>(Sender));

    private void TextPlacementClick(object Sender, RoutedEventArgs Event)
    {
        if (ViewModel.SelectedClip is { } Clip)
        {
            ViewModel.Checkpoint(() =>
            {
                Clip.PositionX = 0.5;
                Clip.PositionY = double.Parse((string)((FrameworkElement)Sender).Tag, CultureInfo.InvariantCulture);
            });
        }
    }
}
