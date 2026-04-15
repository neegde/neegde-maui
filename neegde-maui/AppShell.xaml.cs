namespace neegde_maui;

public partial class AppShell : Shell
{
    public AppShell()
    {
        InitializeComponent();
    }

    void OnLightTheme(object? sender, EventArgs e) =>
        Application.Current!.UserAppTheme = AppTheme.Light;

    void OnDarkTheme(object? sender, EventArgs e) =>
        Application.Current!.UserAppTheme = AppTheme.Dark;
}
