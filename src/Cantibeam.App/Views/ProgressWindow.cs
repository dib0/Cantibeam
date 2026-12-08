using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;

namespace Cantibeam.App.Views;

/// <summary>
/// Shows the steps of a longer task, such as asking an AI service, with a Stop button. Closing the window or
/// pressing Stop cancels the task.
/// </summary>
public sealed class ProgressWindow : Window
{
    private readonly ObservableCollection<string> _steps = [];
    private readonly CancellationTokenSource _cancel;
    private readonly ListBox _list;
    private bool _done;

    private ProgressWindow(string title, CancellationTokenSource cancel)
    {
        _cancel = cancel;
        Title = title;
        Width = 520;
        Height = 360;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var stop = new Button { Content = Services.Loc.T("Stop"), IsCancel = true, HorizontalAlignment = HorizontalAlignment.Right };
        stop.Click += (_, _) => Close();
        _list = new ListBox { ItemsSource = _steps };
        var panel = new DockPanel { Margin = new Thickness(16) };
        var bar = new ProgressBar { IsIndeterminate = true, Margin = new Thickness(0, 0, 0, 12) };
        DockPanel.SetDock(bar, Dock.Top);
        DockPanel.SetDock(stop, Dock.Bottom);
        stop.Margin = new Thickness(0, 12, 0, 0);
        panel.Children.Add(bar);
        panel.Children.Add(stop);
        panel.Children.Add(_list);
        Content = panel;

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
    /// Runs <paramref name="work"/> while the window shows its steps. Returns its result, or null when the user
    /// stopped it. Other exceptions from the work are passed on.
    /// </summary>
    public static async Task<T?> RunAsync<T>(Window owner, string title, string firstStep, Func<Action<string>, CancellationToken, Task<T>> work)
        where T : class
    {
        using var cancel = new CancellationTokenSource();
        var window = new ProgressWindow(title, cancel);
        window._steps.Add(firstStep);

        async Task<T> Run()
        {
            try
            {
                // Off the UI thread, so the window stays responsive while files are read and requests wait.
                return await Task.Run(() => work(window.AddStep, cancel.Token), cancel.Token);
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

    private void AddStep(string step) => Dispatcher.UIThread.Post(() =>
    {
        _steps.Add(step);
        _list.ScrollIntoView(_steps.Count - 1);
    });
}
