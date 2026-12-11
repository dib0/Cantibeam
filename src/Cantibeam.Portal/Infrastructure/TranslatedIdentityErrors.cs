using Cantibeam.Portal.Services;
using Microsoft.AspNetCore.Identity;

namespace Cantibeam.Portal.Infrastructure;

/// <summary>Identity's messages (password rules, address in use) in the language of the request.</summary>
public sealed class TranslatedIdentityErrors : IdentityErrorDescriber
{
    public override IdentityError DefaultError() => Error(nameof(DefaultError), PortalText.T("Something went wrong. Please try again."));

    public override IdentityError PasswordMismatch() => Error(nameof(PasswordMismatch), PortalText.T("The password is not right."));

    public override IdentityError InvalidToken() => Error(nameof(InvalidToken), PortalText.T("This link is no longer valid. Ask for a new one."));

    public override IdentityError InvalidEmail(string? email) => Error(nameof(InvalidEmail), PortalText.T("Enter a valid e-mail address."));

    public override IdentityError InvalidUserName(string? userName) => Error(nameof(InvalidUserName), PortalText.T("Enter a valid e-mail address."));

    public override IdentityError DuplicateEmail(string email) => Error(nameof(DuplicateEmail), PortalText.T("There is already an account with this e-mail address."));

    public override IdentityError DuplicateUserName(string userName) => Error(nameof(DuplicateUserName), PortalText.T("There is already an account with this e-mail address."));

    public override IdentityError PasswordTooShort(int length) => Error(nameof(PasswordTooShort), PortalText.F("Use a password of at least {0} characters.", length));

    public override IdentityError PasswordRequiresUniqueChars(int uniqueChars) =>
        Error(nameof(PasswordRequiresUniqueChars), PortalText.F("Use at least {0} different characters in your password.", uniqueChars));

    public override IdentityError UserLockoutNotEnabled() => DefaultError();

    public override IdentityError RecoveryCodeRedemptionFailed() => Error(nameof(RecoveryCodeRedemptionFailed), PortalText.T("This recovery code is not right or was used already."));

    private static IdentityError Error(string code, string description) => new() { Code = code, Description = description };
}
