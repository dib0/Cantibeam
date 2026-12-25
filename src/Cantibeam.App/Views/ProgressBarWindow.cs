using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Cantibeam.App.Views;

/// <summary>
/// Shows how far a longer task is, such as a download: a line of text and a progress bar, with a Cancel button.
/// Closing the window or pressing Cancel stops the task.
/// </summary>
public sealed class ProgressBarWindow : Window
{
    private readonly CancellationTokenSource _cancel;
    private readonly TextBlock _text;
    private readonly ProgressBar _bar;
    private readonly Lock _gate = new();
    private (string Text, double? Fraction)? _pending;
    private bool _done;

    private ProgressBarWindow(string title, string text, CancellationTokenSource cancel)
    {
        _cancel = cancel;
        Title = title;
        Width = 460;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _text = new TextBlock { Name = "ProgressText", Text = text, TextWrapping = TextWrapping.Wrap };
        _bar = new ProgressBar { Name = "ProgressBar", IsIndeterminate = true, Minimum = 0, Maximum = 100, Height = 18, Margin = new Thickness(0, 12, 0, 0) };
        var stop = new Button { Content = Services.Loc.T("Cancel"), IsCancel = true, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        stop.Click += (_, _) => Close();
        Content = new StackPanel { Margin = new Thickness(20), Children = { _text, _bar, stop } };

        Opened += (_, _) =>
        {
            if (_done)
            {
                Close();
            }
        };
        Closing += (_, _) =>
        {
            if (!_done)
            {
                _cancel.Cancel();
            }
        };
    }

    /// <summary>
    /// Runs <paramref name="work"/> while the window shows what it reports: a text and how far it is, from 0 to 1,
    /// or null while that is not known. Returns its result, or null when the user cancelled. Other exceptions from
    /// the work are passed on.
    /// </summary>
    public static async Task<T?> RunAsync<T>(Window owner, string title, string text, Func<Action<string, double?>, CancellationToken, Task<T>> work)
        where T : class
    {
        using var cancel = new CancellationTokenSource();
        var window = new ProgressBarWindow(title, text, cancel);

        async Task<T> Run()
        {
            try
            {
                // Off the UI thread, so the window stays responsive while the file comes in.
                return await Task.Run(() => work(window.Report, cancel.Token), cancel.Token);
            }
            finally
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    window._done = true;
                    if (window.IsVisible)
                    {
                        window.Close();
                    }
                });
            }
        }

        var task = Run();
        await window.ShowDialog(owner);
        try
        {
            return await task;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            return null;
        }
    }

    // A download reports many times a second: only the latest is shown, one screen update at a time.
    private void Report(string text, double? fraction)
    {
        lock (_gate)
        {
            var waiting = _pending is not null;
            _pending = (text, fraction);
            if (waiting)
            {
                return;
            }
        }

        Dispatcher.UIThread.Post(() =>
        {
            (string Text, double? Fraction) latest;
            lock (_gate)
            {
                latest = _pending!.Value;
                _pending = null;
            }

            _text.Text = latest.Text;
            _bar.IsIndeterminate = latest.Fraction is null;
            _bar.ShowProgressText = latest.Fraction is not null;
            _bar.Value = Math.Clamp(latest.Fraction ?? 0, 0, 1) * 100;
        });
    }
}
