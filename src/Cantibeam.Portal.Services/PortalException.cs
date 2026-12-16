namespace Cantibeam.Portal.Services;

/// <summary>Why an action was refused.</summary>
public enum PortalErrorKind
{
    /// <summary>The input is not acceptable (shown to the user).</summary>
    Invalid,

    /// <summary>The user may not do this.</summary>
    Forbidden,

    /// <summary>The thing does not exist (or belongs to another organisation, which looks the same).</summary>
    NotFound,

    /// <summary>Someone else changed or locked it first.</summary>
    Conflict,

    /// <summary>The portal cannot do this until its administrator fixes something (such as a changed master key).</summary>
    Unavailable,
}

/// <summary>
/// An action the rules refuse. <see cref="Exception.Message"/> is English text that is also the key of its
/// translation, with <see cref="Arguments"/> filled into {0}, {1}... after translating.
/// </summary>
public sealed class PortalException : Exception
{
    public PortalException(PortalErrorKind kind, string message, params object?[] arguments)
        : base(message)
    {
        Kind = kind;
        Arguments = arguments;
    }

    public PortalException()
    {
    }

    public PortalException(string message)
        : base(message)
    {
    }

    public PortalException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public PortalException(PortalErrorKind kind, string message, Exception innerException)
        : base(message, innerException)
    {
        Kind = kind;
    }

    public PortalErrorKind Kind { get; }

    public IReadOnlyList<object?> Arguments { get; } = [];

    internal static PortalException NotFound() => new(PortalErrorKind.NotFound, "This item no longer exists.");

    internal static PortalException Forbidden() => new(PortalErrorKind.Forbidden, "You are not allowed to do this.");

    internal static PortalException Invalid(string message, params object?[] arguments) => new(PortalErrorKind.Invalid, message, arguments);

    internal static PortalException Conflict(string message, params object?[] arguments) => new(PortalErrorKind.Conflict, message, arguments);
}
