using Microsoft.Maui.Storage;

namespace neegde_maui
{
    public partial class App : Application
    {
        const string ThemePreferenceKey = "ui_theme_mode";
        const string ThemeLightDictionaryKey = "ThemeLightDictionary";
        const string ThemeDarkDictionaryKey = "ThemeDarkDictionary";

        bool _followSystemTheme;
        ResourceDictionary? _lightThemeDictionary;
        ResourceDictionary? _darkThemeDictionary;
        readonly ResourceDictionary _activeThemeDictionary = new();

        public App()
        {
            InitializeComponent();
            CacheThemeDictionaries();
            EnsureActiveThemeDictionary();
            ApplySavedThemeMode();
            RequestedThemeChanged += OnRequestedThemeChanged;
        }

        protected override Window CreateWindow(IActivationState? activationState)
        {
            return new Window(new AppShell());
        }

        public string GetThemeMode() =>
            Preferences.Get(ThemePreferenceKey, "system");

        public void SetThemeMode(string mode)
        {
            var normalized = mode?.Trim().ToLowerInvariant() switch
            {
                "light" => "light",
                "dark" => "dark",
                _ => "system"
            };

            Preferences.Set(ThemePreferenceKey, normalized);
            ApplyThemeMode(normalized);
        }

        void ApplySavedThemeMode()
        {
            var mode = Preferences.Get(ThemePreferenceKey, "system");
            ApplyThemeMode(mode);
        }

        void ApplyThemeMode(string mode)
        {
            _followSystemTheme = mode == "system";

            var targetTheme = mode switch
            {
                "light" => AppTheme.Light,
                "dark" => AppTheme.Dark,
                _ => RequestedTheme
            };

            if (targetTheme is AppTheme.Unspecified)
                targetTheme = AppTheme.Dark;

            UserAppTheme = _followSystemTheme ? AppTheme.Unspecified : targetTheme;
            ApplyThemeDictionary(targetTheme);
        }

        void OnRequestedThemeChanged(object? sender, AppThemeChangedEventArgs e)
        {
            if (_followSystemTheme)
                ApplyThemeDictionary(e.RequestedTheme);
        }

        void ApplyThemeDictionary(AppTheme theme)
        {
            var targetDictionary = theme == AppTheme.Light ? _lightThemeDictionary : _darkThemeDictionary;
            if (targetDictionary is null)
                return;

            _activeThemeDictionary.Clear();
            foreach (var key in targetDictionary.Keys)
            {
                var value = targetDictionary[key];
                if (value is not null)
                    _activeThemeDictionary[key] = value;
            }
        }

        void CacheThemeDictionaries()
        {
            if (Resources.TryGetValue(ThemeLightDictionaryKey, out var light) && light is ResourceDictionary lightDictionary)
                _lightThemeDictionary = lightDictionary;

            if (Resources.TryGetValue(ThemeDarkDictionaryKey, out var dark) && dark is ResourceDictionary darkDictionary)
                _darkThemeDictionary = darkDictionary;
        }

        void EnsureActiveThemeDictionary()
        {
            var dictionaries = Resources.MergedDictionaries;
            if (dictionaries.Contains(_activeThemeDictionary))
                return;

            dictionaries.Add(_activeThemeDictionary);
        }
    }
}