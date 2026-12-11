using System.ComponentModel;
using Cantibeam.Portal.ViewModels;
using Microsoft.AspNetCore.Components;

namespace Cantibeam.Portal.Components.Ui;

/// <summary>
/// A page bound to a view model: it gets the view model from the services, loads it, and re-renders whenever a
/// property changes.
/// </summary>
public abstract class ViewModelPage<TViewModel> : ComponentBase, IDisposable
    where TViewModel : ViewModelBase
{
    [Inject]
    protected TViewModel Vm { get; set; } = default!;

    protected override async Task OnInitializedAsync()
    {
        Vm.PropertyChanged += OnViewModelChanged;
        await LoadAsync();
    }

    /// <summary>Loads the view model; called once.</summary>
    protected abstract Task LoadAsync();

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e) => _ = InvokeAsync(StateHasChanged);

    public void Dispose()
    {
        Vm.PropertyChanged -= OnViewModelChanged;
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    /// <summary>Releases what a page holds (such as a timer).</summary>
    protected virtual void Dispose(bool disposing)
    {
    }
}
