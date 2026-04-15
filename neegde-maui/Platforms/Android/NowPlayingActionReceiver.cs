#if ANDROID
using Android.App;
using Android.Content;
using neegde_maui.Services;

namespace neegde_maui;

[BroadcastReceiver(Enabled = true, Exported = false)]
[IntentFilter(new[]
{
    MediaNowPlayingService.ActionPrevious,
    MediaNowPlayingService.ActionSeekBack,
    MediaNowPlayingService.ActionToggle,
    MediaNowPlayingService.ActionSeekForward,
    MediaNowPlayingService.ActionNext,
})]
public sealed class NowPlayingActionReceiver : BroadcastReceiver
{
    public override void OnReceive(Context? context, Intent? intent)
    {
        var action = intent?.Action;
        if (string.IsNullOrWhiteSpace(action))
            return;

        _ = Task.Run(async () =>
        {
            try
            {
                await NeegdeMauiServices.Get<MediaNowPlayingService>()
                    .HandleNotificationActionAsync(action)
                    .ConfigureAwait(false);
            }
            catch
            {
                // Ignore broadcast edge-cases.
            }
        });
    }
}
#endif
