#if ANDROID
using Android.App;
using Android.Content;
using Android.Graphics;
using AndroidX.Core.App;
namespace neegde_maui.Services;

public sealed partial class MediaNowPlayingService
{
    const string ChannelId = "neegde_now_playing";
    const int NotificationId = 4242;

    partial void InitializePlatform()
    {
        var manager = (NotificationManager?)Android.App.Application.Context.GetSystemService(Context.NotificationService);
        if (manager is null)
            return;

        var channel = new NotificationChannel(
            ChannelId,
            "Now Playing",
            NotificationImportance.Low)
        {
            Description = "Управление текущим воспроизведением",
        };
        manager.CreateNotificationChannel(channel);
    }

    partial void PublishPlatform(NowPlayingState state)
    {
        var context = Android.App.Application.Context;
        if (!state.IsVisible)
        {
            NotificationManagerCompat.From(context).Cancel(NotificationId);
            return;
        }

        var openAppIntent = context.PackageManager?.GetLaunchIntentForPackage(context.PackageName!);
        var contentPendingIntent = openAppIntent is null
            ? null
            : PendingIntent.GetActivity(
                context,
                101,
                openAppIntent,
                PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable);

        var builder = new NotificationCompat.Builder(context, ChannelId)
            .SetSmallIcon(Resource.Mipmap.appicon)
            .SetContentTitle(state.Title)
            .SetContentText(string.IsNullOrWhiteSpace(state.StatusText) ? "Воспроизведение" : state.StatusText)
            .SetSubText(BuildTimelineText(state))
            .SetOngoing(true)
            .SetOnlyAlertOnce(true)
            .SetSilent(true)
            .SetCategory(Notification.CategoryTransport)
            .SetVisibility((int)NotificationVisibility.Public)
            .SetPriority((int)NotificationPriority.Low)
            .SetContentIntent(contentPendingIntent)
            .SetWhen(0)
            .SetShowWhen(false)
            .SetColorized(true)
            .SetColor(GetAccentColor(context));

        var coverBitmap = LoadCoverBitmap(state.CoverPathOrUrl);
        if (coverBitmap is not null)
            builder.SetLargeIcon(coverBitmap);

        builder
            .AddAction(BuildAction(context, ActionPrevious, 201, "<<"))
            .AddAction(BuildAction(context, ActionSeekBack, 204, "-10"))
            .AddAction(BuildAction(context, ActionToggle, 202, state.IsPlaying ? "||" : ">"))
            .AddAction(BuildAction(context, ActionSeekForward, 205, "+10"))
            .AddAction(BuildAction(context, ActionNext, 203, ">>"))
            .SetStyle(new AndroidX.Media.App.NotificationCompat.MediaStyle()
                .SetShowActionsInCompactView(1, 2, 3));

        NotificationManagerCompat.From(context).Notify(NotificationId, builder.Build());
    }

    partial void DisposePlatform()
    {
        NotificationManagerCompat.From(Android.App.Application.Context).Cancel(NotificationId);
    }

    static PendingIntent CreateActionIntent(Context context, string action, int requestCode)
    {
        var intent = new Intent(context, typeof(NowPlayingActionReceiver));
        intent.SetAction(action);

        return PendingIntent.GetBroadcast(
            context,
            requestCode,
            intent,
            PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable);
    }

    static NotificationCompat.Action BuildAction(Context context, string action, int requestCode, string title)
        => new(
            Resource.Mipmap.appicon,
            title,
            CreateActionIntent(context, action, requestCode));

    static string BuildTimelineText(NowPlayingState state)
    {
        var position = TimeSpan.FromTicks(Math.Max(0, state.PositionTicks));
        var duration = TimeSpan.FromTicks(Math.Max(0, state.DurationTicks));
        if (duration <= TimeSpan.Zero)
            return FormatTime(position);
        return $"{FormatTime(position)} / {FormatTime(duration)}";
    }

    static string FormatTime(TimeSpan value)
    {
        if (value.TotalHours >= 1)
            return value.ToString(@"hh\:mm\:ss");
        return value.ToString(@"m\:ss");
    }

    static int GetAccentColor(Context context)
    {
        var mode = context.Resources?.Configuration?.UiMode ?? 0;
        var isNight = (mode & Android.Content.Res.UiMode.NightMask) == Android.Content.Res.UiMode.NightYes;
        return Android.Graphics.Color.ParseColor(isNight ? "#FF8A1F" : "#6C5CE7");
    }

    static Bitmap? LoadCoverBitmap(string? pathOrUrl)
    {
        if (string.IsNullOrWhiteSpace(pathOrUrl))
            return null;

        try
        {
            if (File.Exists(pathOrUrl))
                return BitmapFactory.DecodeFile(pathOrUrl);

            if (Uri.TryCreate(pathOrUrl, UriKind.Absolute, out var uri) && uri.IsFile && File.Exists(uri.LocalPath))
                return BitmapFactory.DecodeFile(uri.LocalPath);
        }
        catch
        {
            return null;
        }

        return null;
    }
}
#endif
