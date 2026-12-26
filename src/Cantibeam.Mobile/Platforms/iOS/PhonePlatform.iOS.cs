using System.Globalization;
using BackgroundTasks;
using Cantibeam.Mobile.Ui.Services;
using Foundation;
using UserNotifications;

namespace Cantibeam.Mobile;

/// <summary>Notifications on iOS.</summary>
public sealed partial class PhonePlatform
{
    /// <summary>
    /// Another app opened a file in Cantibeam (iOS put a copy in the app's Inbox folder). False for anything that is
    /// not a file, such as the address the portal answers to after signing in.
    /// </summary>
    internal static bool Opened(Foundation.NSUrl? url)
    {
        if (url is not { IsFileUrl: true, Path: { } path })
        {
            return false;
        }

        _ = Task.Run(async () =>
        {
            byte[]? data = null;
            var scoped = url.StartAccessingSecurityScopedResource();
            try
            {
                await using var stream = File.OpenRead(path);
                data = await ReadSharedAsync(stream);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The page says the file could not be read.
            }
            finally
            {
                if (scoped)
                {
                    url.StopAccessingSecurityScopedResource();
                }
            }

            try
            {
                // The copy iOS made for the app has done its work.
                if (path.Contains("/Inbox/", StringComparison.Ordinal))
                {
                    File.Delete(path);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // It stays until iOS clears it.
            }

            var name = Path.GetFileName(path);
            var type = UniformTypeIdentifiers.UTType.CreateFromExtension(Path.GetExtension(name).TrimStart('.'))?.PreferredMimeType;
            MainThread.BeginInvokeOnMainThread(() => Receive([(name, type, data)]));
        });
        return true;
    }

    /// <summary>The name of the background check; also listed in Info.plist.</summary>
    internal const string NewsTask = "com.cantibeam.app.news";

    /// <summary>The name under which a notification carries its page.</summary>
    internal const string RouteKey = "route";

    public partial Task<bool> CanUseBiometricsAsync()
    {
        using var context = new LocalAuthentication.LAContext();
        return Task.FromResult(context.CanEvaluatePolicy(LocalAuthentication.LAPolicy.DeviceOwnerAuthenticationWithBiometrics, out _));
    }

    // Touch ID or Face ID; the phone's own screen has its own cancel button.
    public async partial Task<bool> BiometricAsync(string title, string cancel)
    {
        using var context = new LocalAuthentication.LAContext { LocalizedCancelTitle = cancel };
        if (!context.CanEvaluatePolicy(LocalAuthentication.LAPolicy.DeviceOwnerAuthenticationWithBiometrics, out _))
        {
            return false;
        }

        var (recognised, _) = await context.EvaluatePolicyAsync(LocalAuthentication.LAPolicy.DeviceOwnerAuthenticationWithBiometrics, title);
        return recognised;
    }

    public async partial Task<bool> AllowNotificationsAsync()
    {
        var (granted, _) = await UNUserNotificationCenter.Current.RequestAuthorizationAsync(UNAuthorizationOptions.Alert | UNAuthorizationOptions.Sound);
        return granted;
    }

    public partial void Notify(MobileNotice notice)
    {
        ArgumentNullException.ThrowIfNull(notice);
        using var content = new UNMutableNotificationContent
        {
            Title = notice.Title,
            Body = notice.Text,
            Sound = UNNotificationSound.Default,
            UserInfo = NSDictionary.FromObjectAndKey(new NSString(notice.Route), new NSString(RouteKey)),
        };
        var request = UNNotificationRequest.FromIdentifier(notice.Id.ToString(CultureInfo.InvariantCulture), content, null);
        UNUserNotificationCenter.Current.AddNotificationRequest(request, null);
    }

    public partial void WatchForNews(bool enabled)
    {
        if (!enabled)
        {
            BGTaskScheduler.Shared.Cancel(NewsTask);
            return;
        }

        // iOS decides when it runs; this only says not sooner than in a quarter of an hour.
        using var request = new BGAppRefreshTaskRequest(NewsTask) { EarliestBeginDate = NSDate.FromTimeIntervalSinceNow(15 * 60) };
#pragma warning disable CA1422 // Its replacement only exists from iOS 27 on.
        BGTaskScheduler.Shared.Submit(request, out _);
#pragma warning restore CA1422
    }
}

/// <summary>Shows notifications also while the app is open, and opens the page of one that is tapped.</summary>
internal sealed class NoticeTaps : UNUserNotificationCenterDelegate
{
    public override void WillPresentNotification(UNUserNotificationCenter center, UNNotification notification, Action<UNNotificationPresentationOptions> completionHandler) =>
        completionHandler(UNNotificationPresentationOptions.Banner | UNNotificationPresentationOptions.Sound);

    public override void DidReceiveNotificationResponse(UNUserNotificationCenter center, UNNotificationResponse response, Action completionHandler)
    {
        PhonePlatform.Route(response.Notification.Request.Content.UserInfo[new NSString(PhonePlatform.RouteKey)]?.ToString());
        completionHandler();
    }
}
