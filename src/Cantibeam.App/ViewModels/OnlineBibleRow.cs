using Cantibeam.Core.Bible;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Cantibeam.App.ViewModels;

/// <summary>An online Bible in Options, to offer in the Bible panel or not.</summary>
public sealed partial class OnlineBibleRow(OnlineBibleInfo info) : ObservableObject
{
    public OnlineBibleInfo Info { get; } = info;

    public string Label => Info.Language.Length > 0 ? $"{Info.Language}: {Info.Name}" : Info.Name;

    [ObservableProperty]
    public partial bool IsChosen { get; set; }
}
