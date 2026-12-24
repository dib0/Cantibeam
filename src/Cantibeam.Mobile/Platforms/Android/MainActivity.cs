using Android.App;
using Android.Content;
using Android.Content.PM;

namespace Cantibeam.Mobile;

[Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, LaunchMode = LaunchMode.SingleTop,
    ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
public class MainActivity : MauiAppCompatActivity
{
}

/// <summary>
/// Receives the portal's answer after signing in: the browser goes to cantibeam://link, which Android hands to this
/// activity, and it passes the answer on to the waiting sign-in.
/// </summary>
[Activity(NoHistory = true, LaunchMode = LaunchMode.SingleTop, Exported = true)]
[IntentFilter([Intent.ActionView], Categories = [Intent.CategoryDefault, Intent.CategoryBrowsable], DataScheme = "cantibeam", DataHost = "link")]
public class LinkCallbackActivity : WebAuthenticatorCallbackActivity
{
}
