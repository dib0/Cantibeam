using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Provider;
using Android.Webkit;
using Cantibeam.Mobile.Ui.Services;

namespace Cantibeam.Mobile;

[Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, LaunchMode = LaunchMode.SingleTop,
    ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
public class MainActivity : MauiAppCompatActivity
{
    protected override void OnCreate(Android.OS.Bundle? savedInstanceState)
    {
        // The pages run under the status bar and the navigation bar on every Android, as Android 15 and later
        // make them do anyway. The pages are dark whatever the phone's theme, so the bars' icons are always light.
        var bars = AndroidX.Activity.SystemBarStyle.Dark(Android.Graphics.Color.Transparent);
        AndroidX.Activity.EdgeToEdge.Enable(this, bars, bars);
        base.OnCreate(savedInstanceState);
        PhonePlatform.Route(Intent?.GetStringExtra(PhonePlatform.RouteExtra));
    }

    // A notification was tapped while the app was open.
    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        PhonePlatform.Route(intent?.GetStringExtra(PhonePlatform.RouteExtra));
    }
}

/// <summary>
/// Receives the portal's answer after signing in: the browser goes to cantibeam://link, which Android hands to this
/// activity, and it passes the answer on to the waiting sign-in.
/// </summary>
/// <summary>
/// Makes Cantibeam one of the apps files can be shared with, one or several at a time. It reads them while the
/// other app still lets it, then opens the app at the page that asks which schedule or chat they go to. Text and
/// links are left to other apps: only files are taken.
/// </summary>
[Activity(Theme = "@android:style/Theme.Translucent.NoTitleBar", NoHistory = true, Exported = true, ExcludeFromRecents = true)]
[IntentFilter([Intent.ActionSend, Intent.ActionSendMultiple], Categories = [Intent.CategoryDefault], DataMimeTypes = ["image/*", "video/*", "audio/*", "application/*"])]
public class ShareActivity : Activity
{
    protected override void OnCreate(Android.OS.Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        var intent = Intent;
        // Read away from the screen's thread: a file in the cloud can take a while.
        _ = Task.Run(async () =>
        {
            var files = await ReadAllAsync(intent);
            RunOnUiThread(() =>
            {
                PhonePlatform.Receive(files);
                var open = new Intent(this, typeof(MainActivity));
                // The app's own window, in front; the page comes from PhonePlatform, as a tapped notification's does.
                open.SetFlags(ActivityFlags.NewTask | ActivityFlags.SingleTop | ActivityFlags.ClearTop);
                StartActivity(open);
                Finish();
            });
        });
    }

    // Android lists what is shared in the intent's clip, for one file and for several alike.
    private async Task<List<(string? Name, string? Type, byte[]? Data)>> ReadAllAsync(Intent? intent)
    {
        var files = new List<(string? Name, string? Type, byte[]? Data)>();
        long room = IMobilePlatform.MaxSharedBytes;
        var count = Math.Min(intent?.ClipData?.ItemCount ?? 0, IMobilePlatform.MaxSharedFiles);
        for (var i = 0; i < count; i++)
        {
            if (intent!.ClipData!.GetItemAt(i)?.Uri is { } uri)
            {
                var file = await ReadAsync(uri, room);
                room -= file.Data?.Length ?? 0;
                files.Add(file);
            }
        }

        if (files.Count == 0)
        {
            // Nothing the app can read: the page says so.
            files.Add((null, intent?.Type, null));
        }

        return files;
    }

    private async Task<(string? Name, string? Type, byte[]? Data)> ReadAsync(Android.Net.Uri uri, long room)
    {
        string? name = null;
        string? type = null;
        try
        {
            if (ContentResolver is not { } resolver)
            {
                return (name, type, null);
            }

            type = resolver.GetType(uri);
            using (var cursor = resolver.Query(uri, [IOpenableColumns.DisplayName], null, null, null))
            {
                if (cursor is not null && cursor.MoveToFirst() && cursor.GetColumnIndex(IOpenableColumns.DisplayName) is >= 0 and var column)
                {
                    name = cursor.GetString(column);
                }
            }

            name ??= uri.LastPathSegment;
            // The name tells the portal what kind of file it is: one without an ending gets it from the type.
            if (!string.IsNullOrEmpty(name) && !Path.HasExtension(name) && type is not null && MimeTypeMap.Singleton?.GetExtensionFromMimeType(type) is { Length: > 0 } ending)
            {
                name += "." + ending;
            }

            await using var stream = resolver.OpenInputStream(uri);
            return (name, type, stream is null ? null : await PhonePlatform.ReadSharedAsync(stream, room));
        }
        catch (Exception)
        {
            // The other app took the file back, or it is gone: the page says it could not be read.
            return (name, type, null);
        }
    }
}

[Activity(NoHistory = true, LaunchMode = LaunchMode.SingleTop, Exported = true)]
[IntentFilter([Intent.ActionView], Categories = [Intent.CategoryDefault, Intent.CategoryBrowsable], DataScheme = "cantibeam", DataHost = "link")]
public class LinkCallbackActivity : WebAuthenticatorCallbackActivity
{
}
