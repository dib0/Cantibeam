using System.Collections.ObjectModel;
using Cantibeam.Core.Bible;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Cantibeam.App.Services;

/// <summary>
/// Listens to the sermon and lists the Bible passages that are named, newest first, so the passage can be put on
/// the screen with one click. References written with numbers in the transcript are found here; when an AI service
/// is set up it also finds the ones spoken in words. Nothing goes on the screen by itself.
/// </summary>
public sealed partial class ScriptureListener : ObservableObject, IDisposable
{
    /// <summary>The most references the list keeps.</summary>
    public const int MaxReferences = 8;

    // The AI gets the last part of the transcript, so a reference cut in two pieces is still whole.
    private const int TranscriptLength = 600;

    private readonly Func<Bible?> _bible;
    private readonly Func<string, CancellationToken, Task<IReadOnlyList<string>>>? _detect;
    private string _transcript = string.Empty;
    private int _pieces;
    private CancellationTokenSource? _cancel;
    private Task _detecting = Task.CompletedTask;

    /// <param name="speech">The microphone as text; shared with the live captions, so the sermon is sent to the AI service once.</param>
    /// <param name="bible">The Bible the references are checked against.</param>
    /// <param name="detect">Asks the AI for the references in a piece of transcript; null when no AI service is set up.</param>
    public ScriptureListener(SharedMicrophone speech, Func<Bible?> bible, Func<string, CancellationToken, Task<IReadOnlyList<string>>>? detect)
    {
        ArgumentNullException.ThrowIfNull(speech);
        Speech = speech;
        _bible = bible;
        _detect = detect;
        speech.Heard += OnSpeech;
        speech.Problem += OnProblem;
    }

    /// <summary>The microphone it listens to.</summary>
    public SharedMicrophone Speech { get; }

    /// <summary>Whether it is listening.</summary>
    [ObservableProperty]
    public partial bool IsOn { get; private set; }

    /// <summary>The references heard, newest first.</summary>
    public ObservableCollection<string> References { get; } = [];

    /// <summary>What it is doing, or why it stopped.</summary>
    [ObservableProperty]
    public partial string Status { get; set; } = string.Empty;

    /// <summary>Every how many pieces of speech the AI is asked; 1 asks after each piece.</summary>
    public int AskEvery { get; init; } = 2;

    /// <summary>The AI requests still running; for tests.</summary>
    public Task Detecting => _detecting;

    public void Start()
    {
        _cancel?.Cancel();
        _cancel = new CancellationTokenSource();
        _transcript = string.Empty;
        _pieces = 0;
        Status = Loc.T("Listening for Bible references...");
        IsOn = true;
        Speech.Hold(this, null); // A microphone that does not open is reported through OnProblem.
    }

    public void Stop()
    {
        _cancel?.Cancel();
        IsOn = false;
        Speech.Release(this);
        Status = string.Empty;
    }

    private void OnSpeech(string text)
    {
        if (IsOn)
        {
            OnHeard(text);
        }
    }

    private void OnProblem(string message, bool stopped)
    {
        if (!IsOn)
        {
            return;
        }

        if (stopped)
        {
            _cancel?.Cancel();
            IsOn = false;
        }

        Status = message;
    }

    /// <summary>Takes in a recognised piece of speech; for the microphone and tests.</summary>
    public void OnHeard(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        _transcript = (_transcript + " " + text.Trim()).Trim();
        if (_transcript.Length > TranscriptLength)
        {
            _transcript = _transcript[^TranscriptLength..];
        }

        if (_bible() is { } bible)
        {
            foreach (var reference in BibleReferenceParser.FindInText(bible, text))
            {
                Add(reference);
            }
        }

        _pieces++;
        if (_detect is not null && _pieces % Math.Max(1, AskEvery) == 0 && _cancel is { IsCancellationRequested: false } cancel)
        {
            _detecting = AfterAsync(_detecting, _transcript, cancel.Token);
        }
    }

    // One request at a time, in order.
    private async Task AfterAsync(Task previous, string transcript, CancellationToken cancellationToken)
    {
        await previous;
        await AskAsync(transcript, cancellationToken);
    }

    private async Task AskAsync(string transcript, CancellationToken cancellationToken)
    {
        try
        {
            var found = await _detect!(transcript, cancellationToken);
            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            foreach (var reference in found)
            {
                // Only what the Bible in use has: the AI may name a book that is not in it, or a verse that does not exist.
                if (_bible() is { } bible && BibleReferenceParser.TryParse(reference, out var parsed)
                    && BibleReferenceParser.Resolve(bible, parsed, out var book).Count > 0 && book is not null)
                {
                    Add(parsed with { BookText = book.Name });
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Ai.AiException ex)
        {
            Status = Loc.T("Bible references could not be found:") + " " + ex.Message;
        }
    }

    private void Add(BibleReference reference) => Add(reference.ToString());

    private void Add(string reference)
    {
        var existing = References.FirstOrDefault(r => string.Equals(r, reference, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            References.Remove(existing);
        }

        References.Insert(0, reference);
        while (References.Count > MaxReferences)
        {
            References.RemoveAt(References.Count - 1);
        }
    }

    public void Dispose()
    {
        _cancel?.Cancel();
        _cancel?.Dispose();
        Speech.Heard -= OnSpeech;
        Speech.Problem -= OnProblem;
        Speech.Release(this);
    }
}
