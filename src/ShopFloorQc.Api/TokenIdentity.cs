using System.Security.Claims;

namespace ShopFloorQc.Api;

/// <summary>Identity taken from a validated JWT (issuer + subject). Used as the acknowledger of an alert.</summary>
public static class TokenIdentity
{
    /// <summary>
    /// Returns <c>issuer|subject</c> from the token, or null when either claim is missing.
    /// The subject is <c>sub</c> (or <see cref="ClaimTypes.NameIdentifier"/>); the issuer is <c>iss</c>, else the
    /// claim issuer when it is not the placeholder <see cref="ClaimsIdentity.DefaultIssuer"/>.
    /// </summary>
    public static string? IssuerAndSubject(ClaimsPrincipal? user)
    {
        if (user is null)
        {
            return null;
        }

        var subjectClaim = user.FindFirst(ClaimTypes.NameIdentifier) ?? user.FindFirst("sub");
        var subject = subjectClaim?.Value;
        if (string.IsNullOrWhiteSpace(subject))
        {
            return null;
        }

        var issuer = user.FindFirst("iss")?.Value;
        if (string.IsNullOrWhiteSpace(issuer))
        {
            issuer = subjectClaim!.Issuer;
        }

        if (string.IsNullOrWhiteSpace(issuer) || issuer == ClaimsIdentity.DefaultIssuer)
        {
            return null;
        }

        return $"{issuer}|{subject}";
    }
}
