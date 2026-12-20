namespace Cantibeam.App.Services;

/// <summary>What to do with unsaved changes before they are lost.</summary>
public enum UnsavedChoice
{
    /// <summary>Do nothing; also the answer when the question is closed.</summary>
    Cancel,
    Save,
    Discard,
}
