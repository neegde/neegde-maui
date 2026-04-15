using CommunityToolkit.Maui;
using Microsoft.Extensions.Logging;
using Microsoft.Maui.Storage;
using Microsoft.Extensions.DependencyInjection;
using neegde_maui.Services;
using Neegde.Core;
using Syncfusion.Maui.Toolkit.Hosting;

namespace neegde_maui;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder
            .UseMauiApp<App>()
            .UseMauiCommunityToolkit()
            .UseMauiCommunityToolkitMediaElement(isAndroidForegroundServiceEnabled: false)
            .ConfigureSyncfusionToolkit()
            .ConfigureFonts(fonts =>
            {
                fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
                fonts.AddFont("OpenSans-Semibold.ttf", "OpenSansSemibold");
                fonts.AddFont("SegoeUI-Semibold.ttf", "SegoeSemibold");
                fonts.AddFont("FluentSystemIcons-Regular.ttf", FluentUI.FontFamily);
            });

#if DEBUG
        builder.Logging.AddDebug();
        builder.Services.AddLogging(configure => configure.AddDebug());
#endif

        var torrentRoot = Path.Combine(FileSystem.AppDataDirectory, "neegde-torrents");
        builder.Services.AddSingleton(_ => new NeegdeTorrentClient(torrentRoot));
        builder.Services.AddSingleton<NeegdeAppSession>();
        builder.Services.AddSingleton<LikedTracksStore>();
        builder.Services.AddSingleton<MediaNowPlayingService>();
        builder.Services.AddSingleton<IMediaNowPlayingService>(sp => sp.GetRequiredService<MediaNowPlayingService>());

        var app = builder.Build();
        NeegdeMauiServices.Provider = app.Services;
        var session = app.Services.GetRequiredService<NeegdeAppSession>();
        session.MaxCacheMegabytes = Preferences.Get("cache_mib", 1024);
        _ = app.Services.GetRequiredService<MediaNowPlayingService>();

        return app;
    }
}
