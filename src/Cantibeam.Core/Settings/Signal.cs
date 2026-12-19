using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Cantibeam.Core.Settings;

/// <summary>How a signal is sent to another program or device.</summary>
public enum SignalKind
{
    Midi,
    Osc,
    Http,
}

/// <summary>A MIDI message to send: its bytes, and whether it is a note that must be let go again.</summary>
public sealed record MidiSignal(byte Status, byte Data1, byte Data2, bool IsNote);

/// <summary>An OSC message to send: where to, its address and its arguments (int, float or string).</summary>
public sealed record OscSignal(string Host, int Port, string Address, IReadOnlyList<object> Arguments)
{
    /// <summary>The message as it goes over the network.</summary>
    public byte[] ToBytes()
    {
        using var stream = new MemoryStream();
        WriteText(stream, Address);
        WriteText(stream, "," + string.Concat(Arguments.Select(a => a switch { int => "i", float => "f", _ => "s" })));
        Span<byte> four = stackalloc byte[4];
        foreach (var argument in Arguments)
        {
            switch (argument)
            {
                case int whole:
                    BinaryPrimitives.WriteInt32BigEndian(four, whole);
                    stream.Write(four);
                    break;
                case float number:
                    BinaryPrimitives.WriteSingleBigEndian(four, number);
                    stream.Write(four);
                    break;
                default:
                    WriteText(stream, argument.ToString() ?? string.Empty);
                    break;
            }
        }

        return stream.ToArray();
    }

    // Text ends with a zero and is filled up with zeros to a multiple of four bytes.
    private static void WriteText(MemoryStream stream, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        stream.Write(bytes);
        stream.Write(new byte[4 - bytes.Length % 4]);
    }
}

/// <summary>A web request to send; <paramref name="Body"/> is null for GET.</summary>
public sealed record HttpSignal(string Method, Uri Address, string? Body);

/// <summary>
/// A named message to lights, a video switcher, OBS or another program. Signals are set up in Options on each
/// computer; schedules, keys and pads only name one, so a schedule from someone else can never make this computer
/// contact an address its user did not set up.
/// </summary>
public sealed record Signal(string Name, SignalKind Kind, string Target)
{
    public const int MaxNameLength = 60;

    /// <summary>As stored in the settings: "osc:Lights dim=192.168.1.20:8000 /cue/1 1".</summary>
    public override string ToString() => $"{Kind.ToString().ToLowerInvariant()}:{Name}={Target}";

    /// <summary>A stored signal; null when its kind, name or target is not valid.</summary>
    public static Signal? Parse(string? stored)
    {
        var colon = stored?.IndexOf(':', StringComparison.Ordinal) ?? -1;
        var equals = colon < 0 ? -1 : stored!.IndexOf('=', colon);
        if (equals < 0)
        {
            return null;
        }

        SignalKind? kind = stored![..colon] switch
        {
            "midi" => SignalKind.Midi,
            "osc" => SignalKind.Osc,
            "http" => SignalKind.Http,
            _ => null,
        };
        return kind is { } known ? Create(stored[(colon + 1)..equals], known, stored[(equals + 1)..]) : null;
    }

    /// <summary>A signal as typed in Options; null when the name is empty or the target cannot be read.</summary>
    public static Signal? Create(string? name, SignalKind kind, string? target)
    {
        // "=" ends the name in the settings.
        var clean = (name ?? string.Empty).Replace('=', '-').Trim();
        clean = clean.Length > MaxNameLength ? clean[..MaxNameLength].TrimEnd() : clean;
        var signal = new Signal(clean, kind, (target ?? string.Empty).Trim());
        var isValid = kind switch
        {
            SignalKind.Midi => signal.AsMidi() is not null,
            SignalKind.Osc => signal.AsOsc() is not null,
            _ => signal.AsHttp() is not null,
        };
        return clean.Length > 0 && isValid ? signal : null;
    }

    /// <summary>The signal called <paramref name="name"/> among stored ones (case ignored), or null.</summary>
    public static Signal? Find(IEnumerable<string> stored, string? name)
    {
        ArgumentNullException.ThrowIfNull(stored);
        return stored.Select(Parse).FirstOrDefault(s => s is not null && string.Equals(s.Name, name?.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>"note 60 [velocity] [channel]", "cc 20 [value] [channel]" or "program 5 [channel]"; null for anything else.</summary>
    public MidiSignal? AsMidi()
    {
        var parts = Target.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || !Number(parts[1], 0, 127, out var number))
        {
            return null;
        }

        // A program change has no value, so its channel comes right after the number.
        var isProgram = parts[0] == "program";
        var channelAt = isProgram ? 2 : 3;
        var value = 127;
        var channel = 1;
        if (parts.Length > channelAt + 1
            || (!isProgram && parts.Length > 2 && !Number(parts[2], 0, 127, out value))
            || (parts.Length > channelAt && !Number(parts[channelAt], 1, 16, out channel)))
        {
            return null;
        }

        return parts[0] switch
        {
            "note" => new MidiSignal((byte)(0x90 | (channel - 1)), (byte)number, (byte)value, IsNote: true),
            "cc" or "control" => new MidiSignal((byte)(0xB0 | (channel - 1)), (byte)number, (byte)value, IsNote: false),
            "program" => new MidiSignal((byte)(0xC0 | (channel - 1)), (byte)number, 0, IsNote: false),
            _ => null,
        };
    }

    private static bool Number(string text, int min, int max, out int number) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out number) && number >= min && number <= max;

    /// <summary>"host:port /address values"; null for anything else. Quotes keep words together.</summary>
    public OscSignal? AsOsc()
    {
        var parts = Words(Target);
        if (parts.Count < 2 || !parts[1].Text.StartsWith('/'))
        {
            return null;
        }

        var to = parts[0].Text;
        var colon = to.LastIndexOf(':');
        return colon > 0 && Number(to[(colon + 1)..], 1, 65535, out var port)
            ? new OscSignal(to[..colon], port, parts[1].Text, [.. parts.Skip(2).Select(Argument)])
            : null;
    }

    private static object Argument((string Text, bool Quoted) word)
    {
        if (!word.Quoted && int.TryParse(word.Text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var whole))
        {
            return whole;
        }

        return !word.Quoted && float.TryParse(word.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && float.IsFinite(number)
            ? number
            : word.Text;
    }

    private static List<(string Text, bool Quoted)> Words(string text)
    {
        var words = new List<(string, bool)>();
        var i = 0;
        while (i < text.Length)
        {
            if (text[i] == ' ')
            {
                i++;
                continue;
            }

            var quoted = text[i] == '"';
            var start = quoted ? i + 1 : i;
            var end = text.IndexOf(quoted ? '"' : ' ', start);
            end = end < 0 ? text.Length : end;
            words.Add((text[start..end], quoted));
            i = end + 1;
        }

        return words;
    }

    /// <summary>"http://address" or "GET http://address", or "POST http://address text"; null for anything else.</summary>
    public HttpSignal? AsHttp()
    {
        var parts = Target.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            return null;
        }

        var method = parts[0].ToUpperInvariant();
        if (method is not ("GET" or "POST" or "PUT"))
        {
            parts = ["GET", .. parts];
            method = "GET";
        }

        var hasBody = method != "GET";
        if (parts.Length < 2 || (!hasBody && parts.Length > 2)
            || !Uri.TryCreate(parts[1], UriKind.Absolute, out var address) || address.Scheme is not ("http" or "https"))
        {
            return null;
        }

        return new HttpSignal(method, address, hasBody ? string.Join(' ', parts.Skip(2)) : null);
    }
}
