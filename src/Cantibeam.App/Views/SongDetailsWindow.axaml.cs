using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Cantibeam.App.ViewModels;
using Cantibeam.Core.Songs;

namespace Cantibeam.App.Views;

public partial class SongDetailsWindow : Window
{
    // There is no event for a changed clipboard. It is only read while the user looks up numbers on SongSelect.
    private readonly DispatcherTimer _clipboardTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private SongDetailsViewModel? _vm;
    private bool _reading;

    public SongDetailsWindow()
    {
        InitializeComponent();
        _clipboardTimer.Tick += async (_, _) => await ReadClipboardAsync();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        _vm?.PropertyChanged -= OnViewModelChanged;
        _vm = DataContext as SongDetailsViewModel;
        _vm?.PropertyChanged += OnViewModelChanged;
    }

    private async void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(SongDetailsViewModel.IsLookingUp))
        {
            return;
        }

        if (_vm?.IsLookingUp != true)
        {
            _clipboardTimer.Stop();
        }
        else if (!_clipboardTimer.IsEnabled)
        {
            // An address copied before belongs to another song.
            if (SongSelectAddress.Number(await CopiedTextAsync()) is not null)
            {
                await ClearClipboardAsync();
            }

            if (_vm?.IsLookingUp == true && IsVisible)
            {
                _clipboardTimer.Start();
            }
        }
    }

    /// <summary>Gives a copied SongSelect address to the view model, and takes it off the clipboard so it is used once.</summary>
    internal async Task ReadClipboardAsync()
    {
        if (_reading || _vm is null)
        {
            return;
        }

        _reading = true;
        try
        {
            if (SongSelectAddress.Number(await CopiedTextAsync()) is { } number && _vm.IsLookingUp)
            {
                // Cleared before the next search opens: the next song can have the same address when it is a copy.
                await ClearClipboardAsync();
                await _vm.TakeNumberAsync(number);
            }
        }
        finally
        {
            _reading = false;
        }
    }

    private async Task<string?> CopiedTextAsync()
    {
        try
        {
            return Clipboard is { } clipboard ? await clipboard.TryGetTextAsync() : null;
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException or TimeoutException)
        {
            return null; // Another program has the clipboard; the next look is half a second away.
        }
    }

    private async Task ClearClipboardAsync()
    {
        try
        {
            await (Clipboard?.ClearAsync() ?? Task.CompletedTask);
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException or TimeoutException)
        {
            // Another program has the clipboard.
        }
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();

    protected override void OnClosed(EventArgs e)
    {
        _clipboardTimer.Stop();
        _vm?.StopLookUpCommand.Execute(null);

        // No more questions to the AI service once nobody sees the answers.
        _vm?.AskCommand.Cancel();
        base.OnClosed(e);
    }
}
