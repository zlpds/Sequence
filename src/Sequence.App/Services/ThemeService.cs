using System.Windows;

namespace Sequence.App.Services;

public static class ThemeService
{
    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Config.AppName, "theme.txt");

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
        if (Save)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            File.WriteAllText(SettingsPath, Name);
        }
    }
}
