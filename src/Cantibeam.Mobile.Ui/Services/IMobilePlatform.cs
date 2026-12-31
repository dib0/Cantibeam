namespace Cantibeam.Mobile.Ui.Services;

/// <summary>What the pages need from the phone itself; the Android and iOS apps supply it.</summary>
public interface IMobilePlatform
{
    /// <summary>The phone's name, to tell linked apps apart on the portal.</summary>
    string DeviceName { get; }

    /// <summary>The language of the phone, as a two-letter code.</summary>
    string Language { get; }

    /// <summary>
    /// Opens <paramref name="address"/> in the phone's browser for signing in, and waits until the browser comes back
    /// to an address that starts with <paramref name="callback"/>. Returns that address, or null when the person
    /// closed the browser.
    /// </summary>
    Task<Uri?> SignInAsync(Uri address, Uri callback, CancellationToken cancellationToken = default);

    /// <summary>Opens an address in the phone's browser.</summary>
    Task OpenAsync(Uri address);

    /// <summary>
    /// Hands an address to the phone's other apps: the person chooses the app (a messenger, mail) to send it with.
    /// <paramref name="title"/> says what it is.
    /// </summary>
    Task ShareLinkAsync(string title, Uri address);

    /// <summary>Lets the person choose a file to share; null when they chose none.</summary>
    Task<PickedFile?> PickFileAsync();

    /// <summary>
    /// Lets the person choose a picture for their profile photo and answers it made small (a square of at most 256
    /// pixels, as a JPEG); null when they chose none.
    /// </summary>
    Task<byte[]?> PickPhotoAsync();

    /// <summary>Hands a file to the phone, to open or keep it with another app.</summary>
    Task SaveFileAsync(string name, string contentType, byte[] data);

    /// <summary>Asks the person whether the app may show notifications; false when they refuse or refused before.</summary>
    Task<bool> AllowNotificationsAsync();

    /// <summary>Shows a notification; tapping it opens the app at the notice's page.</summary>
    void Notify(MobileNotice notice);

    /// <summary>
    /// Has the phone run <see cref="MobileNews.CheckAsync"/> now and then while the app is closed, or stops that.
    /// The phone decides when: about every 15 minutes, less often while it saves its battery.
    /// </summary>
    void WatchForNews(bool enabled);

    /// <summary>Raised when the person tapped a notification while the app was open; <see cref="TakeRoute"/> says which page.</summary>
    event Action? RouteRequested;

    /// <summary>The page of a notification the person tapped, once; null when there is none.</summary>
    string? TakeRoute();

    /// <summary>The page that asks where a file shared with Cantibeam goes; the phone opens it as it does a notification's.</summary>
    public const string ShareRoute = "share";

    /// <summary>
    /// The files the person shared with Cantibeam from another app, once; none when there are none. A file the phone
    /// could not read, or one that no longer fits in <see cref="MaxSharedBytes"/>, comes without content.
    /// </summary>
    IReadOnlyList<PickedFile> TakeSharedFiles();

    /// <summary>The most the app takes from another app in one go, all files together: they are held in memory while they are sent.</summary>
    public const int MaxSharedBytes = 100 * 1024 * 1024;

    /// <summary>The most files the app takes from another app in one go.</summary>
    public const int MaxSharedFiles = 20;

    /// <summary>True when the phone has a fingerprint or face set up that an app may ask for.</summary>
    Task<bool> CanUseBiometricsAsync();

    /// <summary>
    /// Asks for the person's fingerprint or face, under <paramref name="title"/> and with a button that says
    /// <paramref name="cancel"/>; true when the phone recognised them.
    /// </summary>
    Task<bool> BiometricAsync(string title, string cancel);

    /// <summary>Raised when the app goes out of sight: the person went to another app or turned the screen off.</summary>
    event Action? LeftApp;

    /// <summary>Raised when the app is on screen again.</summary>
    event Action? CameBack;

    /// <summary>Keeps the screen from turning off while the person reads along (the songs of a service), or lets it again.</summary>
    void KeepScreenOn(bool awake);

    /// <summary>
    /// A text kept in a file of the app's own folder on the phone, or null: for what is too large for the protected
    /// storage, such as a schedule to read without a connection. <paramref name="name"/> has letters, digits, a dot
    /// and a hyphen only.
    /// </summary>
    Task<string?> ReadFileAsync(string name);

    /// <summary>Keeps a text in a file of the app's own folder; null removes the file.</summary>
    Task WriteFileAsync(string name, string? text);

    /// <summary>A value kept in the phone's protected storage, or null.</summary>
    Task<string?> ReadAsync(string key);

    /// <summary>Keeps a value in the phone's protected storage; null removes it.</summary>
    Task WriteAsync(string key, string? value);
}
