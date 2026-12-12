using System.Windows;

namespace Sequence.App.Services;

public static class ThemeService
{
    private static readonly string SettingsPath = Path.Combine(Config.DataFolder, "theme.txt");

    public static string Current { get; private set; } = Config.DefaultTheme;

    public static void LoadSaved()
    {
        string Saved = File.Exists(SettingsPath) ? File.ReadAllText(SettingsPath).Trim() : Config.DefaultTheme;
        Apply(Config.Themes.Contains(Saved) ? Saved : Config.DefaultTheme, false);
    }

    public static void Apply(string Name, bool Save = true)
    {
        Application.Current.Resources.MergedDictionaries[0] = new ResourceDictionary
        {
            Source = new Uri($"pack://application:,,,/Sequence;component/Themes/{Name}.xaml", UriKind.Absolute)
        };
        Current = Name;
        foreach (Window Open in Application.Current.Windows)
        {
            Redraw(Open);
        }

        if (Save)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            File.WriteAllText(SettingsPath, Name);
        }
    }

    private static void Redraw(DependencyObject Parent)
    {
        for (int Index = 0; Index < System.Windows.Media.VisualTreeHelper.GetChildrenCount(Parent); Index++)
        {
            DependencyObject Child = System.Windows.Media.VisualTreeHelper.GetChild(Parent, Index);
            if (Child is FrameworkElement Text && Text.GetType().Name == "TextBoxView")
            {
                Text.InvalidateMeasure();
                Text.InvalidateVisual();
            }

            Redraw(Child);
        }
    }
}
