using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Cantibeam.Mobile.Ui.Services;

/// <summary>
/// The lock on the app itself: a PIN code the person chooses, and the phone's fingerprint or face in its place once
/// the PIN code is set. The app is locked when it starts, and when the person comes back to it after it was out of
/// sight for longer than they chose (at once, or after some minutes). The lock keeps the pages from someone who
/// holds the phone; what the app stores is protected by the phone, as before, not by the PIN code.
/// </summary>
public sealed class AppLock(IMobilePlatform platform, TimeProvider? clock = null) : IDisposable
{
    /// <summary>The PIN code as iterations, salt and hash; nothing while there is no lock.</summary>
    internal const string PinKey = "cantibeam.lock.pin";

    /// <summary>"1" while fingerprint or face may open the app.</summary>
    internal const string BiometricsKey = "cantibeam.lock.biometrics";

    /// <summary>The minutes the app stays open after the person left it.</summary>
    internal const string AfterKey = "cantibeam.lock.after";

    /// <summary>Wrong attempts in a row, and until when no new attempt counts.</summary>
    internal const string FailsKey = "cantibeam.lock.fails";

    public const int MinLength = 4;

    public const int MaxLength = 8;

    /// <summary>Wrong attempts before the app makes the person wait.</summary>
    public const int FreeAttempts = 5;

    private const int Iterations = 100_000;

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private bool _started;
    private string? _pin;
    private int _fails;
    private DateTimeOffset _waitUntil;
    private DateTimeOffset? _leftAt;

    /// <summary>The minutes to choose from; 0 locks as soon as the person leaves the app.</summary>
    public static IReadOnlyList<int> Choices { get; } = [0, 1, 2, 5, 10];

    /// <summary>True while a PIN code is set.</summary>
    public bool IsSet => _pin is not null;

    /// <summary>True while the app shows nothing but the lock.</summary>
    public bool IsLocked { get; private set; }

    /// <summary>True while fingerprint or face may open the app.</summary>
    public bool UseBiometrics { get; private set; }

    /// <summary>The minutes the app stays open after the person left it.</summary>
    public int Minutes { get; private set; } = 1;

    /// <summary>The seconds to wait before a PIN code is looked at again, after too many wrong ones.</summary>
    public int WaitSeconds => Math.Max(0, (int)Math.Ceiling((_waitUntil - _clock.GetUtcNow()).TotalSeconds));

    /// <summary>Raised when the app locks or opens, or the lock's settings change.</summary>
    public event Action? Changed;

    /// <summary>True for a PIN code of 4 to 8 digits.</summary>
    public static bool IsValid(string? pin) => pin is { Length: >= MinLength and <= MaxLength } && pin.All(char.IsAsciiDigit);

    /// <summary>Reads the lock; an app that starts with a PIN code set starts locked.</summary>
    public async Task StartAsync()
    {
        if (_started)
        {
            return;
        }

        _started = true;
        _pin = await platform.ReadAsync(PinKey);
        UseBiometrics = _pin is not null && await platform.ReadAsync(BiometricsKey) == "1";
        if (int.TryParse(await platform.ReadAsync(AfterKey), NumberStyles.None, CultureInfo.InvariantCulture, out var minutes) && Choices.Contains(minutes))
        {
            Minutes = minutes;
        }

        var fails = (await platform.ReadAsync(FailsKey) ?? string.Empty).Split('|');
        if (fails.Length == 2 && int.TryParse(fails[0], NumberStyles.None, CultureInfo.InvariantCulture, out var count)
            && long.TryParse(fails[1], NumberStyles.None, CultureInfo.InvariantCulture, out var until))
        {
            _fails = count;
            _waitUntil = DateTimeOffset.FromUnixTimeSeconds(until);
        }

        IsLocked = IsSet;
        platform.LeftApp += Left;
        platform.CameBack += Back;
    }

    /// <summary>Sets the PIN code; false when it is not 4 to 8 digits. The app stays open.</summary>
    public async Task<bool> SetPinAsync(string pin)
    {
        if (!IsValid(pin))
        {
            return false;
        }

        var salt = RandomNumberGenerator.GetBytes(16);
        _pin = string.Create(CultureInfo.InvariantCulture, $"{Iterations}.{Convert.ToBase64String(salt)}.{Convert.ToBase64String(Hash(pin, salt, Iterations))}");
        await platform.WriteAsync(PinKey, _pin);
        await ForgiveAsync();
        Changed?.Invoke();
        return true;
    }

    /// <summary>Opens the app with the PIN code; false when it is wrong, or when the person has to wait first.</summary>
    public async Task<bool> UnlockAsync(string pin)
    {
        if (!await VerifyAsync(pin))
        {
            return false;
        }

        Open();
        return true;
    }

    /// <summary>Opens the app with the phone's fingerprint or face, when the person turned that on.</summary>
    public async Task<bool> UnlockWithBiometricsAsync(string title, string cancel)
    {
        if (!IsSet || !UseBiometrics || !await platform.BiometricAsync(title, cancel))
        {
            return false;
        }

        Open();
        return true;
    }

    /// <summary>True when this phone has a fingerprint or face set up.</summary>
    public Task<bool> CanUseBiometricsAsync() => platform.CanUseBiometricsAsync();

    /// <summary>
    /// Turns opening with fingerprint or face on or off. Turning it on asks for the fingerprint or face once; false
    /// when the phone has none, or did not recognise the person.
    /// </summary>
    public async Task<bool> SetBiometricsAsync(bool on, string title, string cancel)
    {
        if (on && (!IsSet || !await platform.CanUseBiometricsAsync() || !await platform.BiometricAsync(title, cancel)))
        {
            return false;
        }

        UseBiometrics = on;
        await platform.WriteAsync(BiometricsKey, on ? "1" : null);
        Changed?.Invoke();
        return true;
    }

    /// <summary>Chooses how long the app stays open after the person left it.</summary>
    public async Task SetMinutesAsync(int minutes)
    {
        if (Choices.Contains(minutes))
        {
            Minutes = minutes;
            await platform.WriteAsync(AfterKey, minutes.ToString(CultureInfo.InvariantCulture));
            Changed?.Invoke();
        }
    }

    /// <summary>Takes the lock away; the person enters the PIN code once more. False when it is wrong.</summary>
    public async Task<bool> RemoveAsync(string pin)
    {
        if (!await VerifyAsync(pin))
        {
            return false;
        }

        await ClearAsync();
        return true;
    }

    /// <summary>Takes the lock away without asking: the phone is unlinked, so there is nothing left to keep closed.</summary>
    public async Task ClearAsync()
    {
        _pin = null;
        UseBiometrics = false;
        IsLocked = false;
        await platform.WriteAsync(PinKey, null);
        await platform.WriteAsync(BiometricsKey, null);
        await ForgiveAsync();
        Changed?.Invoke();
    }

    public void Dispose()
    {
        platform.LeftApp -= Left;
        platform.CameBack -= Back;
    }

    private void Open()
    {
        IsLocked = false;
        _leftAt = null;
        Changed?.Invoke();
    }

    private void Close()
    {
        if (IsSet && !IsLocked)
        {
            IsLocked = true;
            Changed?.Invoke();
        }
    }

    // Out of sight: with "at once" the app locks now, so that nothing shows when it comes back.
    private void Left()
    {
        _leftAt = _clock.GetUtcNow();
        if (Minutes == 0)
        {
            Close();
        }
    }

    private void Back()
    {
        if (_leftAt is { } left && _clock.GetUtcNow() - left >= TimeSpan.FromMinutes(Minutes))
        {
            Close();
        }

        _leftAt = null;
    }

    private async Task<bool> VerifyAsync(string? pin)
    {
        var parts = (_pin ?? string.Empty).Split('.');
        if (parts.Length != 3 || WaitSeconds > 0 || string.IsNullOrEmpty(pin))
        {
            return false;
        }

        var hash = Hash(pin, Convert.FromBase64String(parts[1]), int.Parse(parts[0], CultureInfo.InvariantCulture));
        if (CryptographicOperations.FixedTimeEquals(hash, Convert.FromBase64String(parts[2])))
        {
            await ForgiveAsync();
            return true;
        }

        // Each wrong code after the first few doubles the wait, up to a quarter of an hour.
        _fails++;
        if (_fails >= FreeAttempts)
        {
            _waitUntil = _clock.GetUtcNow().AddSeconds(Math.Min(900, 30 * Math.Pow(2, Math.Min(_fails - FreeAttempts, 10))));
        }

        await platform.WriteAsync(FailsKey, string.Create(CultureInfo.InvariantCulture, $"{_fails}|{_waitUntil.ToUnixTimeSeconds()}"));
        return false;
    }

    private async Task ForgiveAsync()
    {
        _fails = 0;
        _waitUntil = default;
        await platform.WriteAsync(FailsKey, null);
    }

    private static byte[] Hash(string pin, byte[] salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(pin), salt, iterations, HashAlgorithmName.SHA256, 32);
}
