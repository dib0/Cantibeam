using BackgroundTasks;
using Cantibeam.Mobile.Ui.Services;
using Foundation;
using UIKit;
using UserNotifications;

namespace Cantibeam.Mobile;

[Register("AppDelegate")]
public class AppDelegate : MauiUIApplicationDelegate
{
    protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();

    public override bool FinishedLaunching(UIApplication application, NSDictionary? launchOptions)
    {
        // Both must be in place before the app has finished starting.
        UNUserNotificationCenter.Current.Delegate = new NoticeTaps();
        BGTaskScheduler.Shared.Register(PhonePlatform.NewsTask, null, CheckForNews);
        return base.FinishedLaunching(application, launchOptions);
    }

    // iOS runs this now and then while notifications are on, also when the app is not on screen.
    private static void CheckForNews(BGTask task)
    {
        if (IPlatformApplication.Current?.Services.GetService<MobileNews>() is not { } news)
        {
            task.SetTaskCompleted(false);
            return;
        }

        _ = Task.Run(async () =>
        {
            var done = false;
            try
            {
                using var time = new CancellationTokenSource(TimeSpan.FromSeconds(25));
                await news.CheckAsync(time.Token);
                done = true;
            }
            catch (Exception)
            {
                // The next run tries again.
            }
            finally
            {
                // Each run asks for the next one.
                if (news.IsOn)
                {
                    IPlatformApplication.Current?.Services.GetService<IMobilePlatform>()?.WatchForNews(true);
                }

                task.SetTaskCompleted(done);
            }
        });
    }
}

[Register("SceneDelegate")]
public class SceneDelegate : MauiUISceneDelegate
{
}
