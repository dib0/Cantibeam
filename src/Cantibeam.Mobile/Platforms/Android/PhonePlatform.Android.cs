using Android.App;
using Android.App.Job;
using Android.Content;
using AndroidX.Core.App;
using Cantibeam.Mobile.Ui.Services;

namespace Cantibeam.Mobile;

/// <summary>Notifications on Android.</summary>
public sealed partial class PhonePlatform
{
    /// <summary>The name under which a notification's page travels to the app.</summary>
    internal const string RouteExtra = "cantibeam.route";

    private const string Channel = "news";
    private const int NewsJobId = 2027;
    private const long QuarterHour = 15 * 60 * 1000;

    public async partial Task<bool> AllowNotificationsAsync()
    {
        // Android 13 and later ask the person; earlier versions allow notifications until they are turned off.
        var answer = await MainThread.InvokeOnMainThreadAsync(Permissions.RequestAsync<Permissions.PostNotifications>);
        return answer == PermissionStatus.Granted && NotificationManagerCompat.From(Android.App.Application.Context)?.AreNotificationsEnabled() == true;
    }

    // The phone's own fingerprint and face screen exists in this form from Android 11.
    public partial Task<bool> CanUseBiometricsAsync() => Task.FromResult(
        OperatingSystem.IsAndroidVersionAtLeast(30)
        && Android.App.Application.Context.GetSystemService(Context.BiometricService) is Android.Hardware.Biometrics.BiometricManager manager
        && manager.CanAuthenticate((int)Android.Hardware.Biometrics.BiometricManagerAuthenticators.BiometricWeak) == Android.Hardware.Biometrics.BiometricCode.Success);

    public partial Task<bool> BiometricAsync(string title, string cancel)
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(30) || Platform.CurrentActivity is not { MainExecutor: { } executor } activity)
        {
            return Task.FromResult(false);
        }

        var answer = new BiometricAnswer();
        using var builder = new Android.Hardware.Biometrics.BiometricPrompt.Builder(activity);
        var prompt = builder.SetTitle(title)
            .SetAllowedAuthenticators((int)Android.Hardware.Biometrics.BiometricManagerAuthenticators.BiometricWeak)
            .SetNegativeButton(cancel, executor, answer)
            .Build();
        prompt.Authenticate(new Android.OS.CancellationSignal(), executor, answer);
        return answer.Task;
    }

    // What the phone says after asking for a fingerprint or face. A finger that is not recognised lets the person
    // try again on the phone's own screen; only giving up, or an error, ends it.
    private sealed class BiometricAnswer : Android.Hardware.Biometrics.BiometricPrompt.AuthenticationCallback, IDialogInterfaceOnClickListener
    {
        private readonly TaskCompletionSource<bool> _done = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<bool> Task => _done.Task;

        public override void OnAuthenticationSucceeded(Android.Hardware.Biometrics.BiometricPrompt.AuthenticationResult? result) => _done.TrySetResult(true);

        public override void OnAuthenticationError(Android.Hardware.Biometrics.BiometricErrorCode errorCode, Java.Lang.ICharSequence? errString) => _done.TrySetResult(false);

        public void OnClick(IDialogInterface? dialog, int which) => _done.TrySetResult(false);
    }

    public partial void Notify(MobileNotice notice)
    {
        ArgumentNullException.ThrowIfNull(notice);
        var context = Android.App.Application.Context;
        if (NotificationManagerCompat.From(context) is not { } manager || !manager.AreNotificationsEnabled())
        {
            return;
        }

        if (OperatingSystem.IsAndroidVersionAtLeast(26))
        {
            manager.CreateNotificationChannel(new NotificationChannel(Channel, "Cantibeam", NotificationImportance.Default));
        }

        var open = new Intent(context, typeof(MainActivity));
        open.SetFlags(ActivityFlags.SingleTop | ActivityFlags.ClearTop);
        open.PutExtra(RouteExtra, notice.Route);
        var tap = PendingIntent.GetActivity(context, notice.Id, open, PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable);
        using var builder = new NotificationCompat.Builder(context, Channel);
        builder.SetSmallIcon(Resource.Drawable.ic_notify);
        builder.SetContentTitle(notice.Title);
        // Closed it shows the newest line, opened all of them.
        builder.SetContentText(notice.Text[(notice.Text.LastIndexOf('\n') + 1)..]);
        using var all = new NotificationCompat.BigTextStyle();
        all.BigText(notice.Text);
        builder.SetStyle(all);
        // Private is what Android itself assumes: on a locked phone it shows the text only when the person lets
        // notifications show what they say there, and nothing when they turned notifications off for the lock screen.
        builder.SetVisibility(NotificationCompat.VisibilityPrivate);
        if (notice.Hidden is { } hidden)
        {
            // What a locked phone shows while it hides the content: how many, not from whom or what.
            using var covered = new NotificationCompat.Builder(context, Channel);
            covered.SetSmallIcon(Resource.Drawable.ic_notify);
            covered.SetContentTitle("Cantibeam");
            covered.SetContentText(hidden);
            builder.SetPublicVersion(covered.Build());
            if (hidden != notice.Text)
            {
                builder.SetSubText(hidden);
            }
        }

        builder.SetContentIntent(tap);
        builder.SetAutoCancel(true);
        builder.SetCategory(NotificationCompat.CategoryMessage);
        if (builder.Build() is { } built)
        {
            manager.Notify(notice.Id, built);
        }
    }

    public partial void WatchForNews(bool enabled)
    {
        var context = Android.App.Application.Context;
        if (context.GetSystemService(Context.JobSchedulerService) is not JobScheduler jobs)
        {
            return;
        }

        if (!enabled)
        {
            jobs.Cancel(NewsJobId);
            return;
        }

        // Left alone when it is already planned, so it keeps its rhythm.
        if (jobs.GetPendingJob(NewsJobId) is not null)
        {
            return;
        }

        using var job = new JobInfo.Builder(NewsJobId, new ComponentName(context, Java.Lang.Class.FromType(typeof(NewsJob))));
        job.SetPeriodic(QuarterHour);
        job.SetRequiredNetworkType(NetworkType.Any);
        job.SetPersisted(true);
        if (job.Build() is { } planned)
        {
            jobs.Schedule(planned);
        }
    }
}

/// <summary>
/// Android runs this about every quarter of an hour while notifications are on, also when the app is closed: it asks
/// the portal for news and shows a notification for what is new.
/// </summary>
[Service(Name = "com.cantibeam.app.NewsJob", Permission = "android.permission.BIND_JOB_SERVICE", Exported = true)]
public class NewsJob : JobService
{
    public override bool OnStartJob(JobParameters? @params)
    {
        if (IPlatformApplication.Current?.Services.GetService<MobileNews>() is not { } news)
        {
            return false;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                await news.CheckAsync(limit.Token);
            }
            catch (Exception)
            {
                // Nothing to tell anyone in the background; the next run tries again.
            }
            finally
            {
                JobFinished(@params, false);
            }
        });
        return true;
    }

    public override bool OnStopJob(JobParameters? @params) => false;
}
