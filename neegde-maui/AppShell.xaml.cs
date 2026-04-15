namespace neegde_maui;

public partial class AppShell : Shell
{
    const double LockedFlyoutMinWidth = 960;
    double _lastWidth;

    public AppShell()
    {
        InitializeComponent();
        SizeChanged += OnShellSizeChanged;
        UpdateFlyoutBehavior(Width);
    }

    void OnSystemTheme(object? sender, EventArgs e) =>
        (Application.Current as App)?.SetThemeMode("system");

    void OnLightTheme(object? sender, EventArgs e) =>
        (Application.Current as App)?.SetThemeMode("light");

    void OnDarkTheme(object? sender, EventArgs e) =>
        (Application.Current as App)?.SetThemeMode("dark");

    void OnShellSizeChanged(object? sender, EventArgs e) =>
        UpdateFlyoutBehavior(Width);

    void UpdateFlyoutBehavior(double width)
    {
        if (width <= 0 || Math.Abs(width - _lastWidth) < 0.5)
            return;

        _lastWidth = width;

        // На широких экранах меню закреплено, на узких/вертикальных — выдвижное.
        FlyoutBehavior = width >= LockedFlyoutMinWidth
            ? FlyoutBehavior.Locked
            : FlyoutBehavior.Flyout;
    }
}
