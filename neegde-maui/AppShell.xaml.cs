namespace neegde_maui;

public partial class AppShell : Shell
{
    public AppShell()
    {
        InitializeComponent();
    }

    void OnSystemTheme(object? sender, EventArgs e) =>
        (Application.Current as App)?.SetThemeMode("system");

    void OnLightTheme(object? sender, EventArgs e) =>
        (Application.Current as App)?.SetThemeMode("light");

    void OnDarkTheme(object? sender, EventArgs e) =>
        (Application.Current as App)?.SetThemeMode("dark");
}
