using System.Security.Claims;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace ShopFloorQc.Api;

/// <summary>
/// Identity is only the JWT <c>sub</c> and <c>iss</c> claims. There is no fallback to
/// <c>nameid</c>, <see cref="ClaimTypes.NameIdentifier"/>, or any other mapped claim.
/// </summary>
public static class TokenIdentity
{
    /// <summary>The only accepted subject claim type (JWT <c>sub</c>).</summary>
    public const string SubjectClaim = "sub";

    /// <summary>The only accepted issuer claim type (JWT <c>iss</c>).</summary>
    public const string IssuerClaim = "iss";

    /// <summary>Default role claim type (<c>Authentication:RoleClaimType</c>) after inbound claim mapping is disabled.</summary>
    public const string RoleClaim = "role";

    /// <summary>
    /// Subject and issuer from the JWT (or from the principal's <c>sub</c> and <c>iss</c> claims only).
    /// False when either is missing, empty or whitespace.
    /// </summary>
    public static bool TryGet(SecurityToken? token, ClaimsPrincipal? user, out string subject, out string issuer)
    {
        subject = "";
        issuer = "";

        if (token is JsonWebToken jwt)
        {
            if (jwt.TryGetClaim(SubjectClaim, out var subClaim) && !string.IsNullOrWhiteSpace(subClaim.Value))
            {
                subject = subClaim.Value;
            }

            if (!string.IsNullOrWhiteSpace(jwt.Issuer) && jwt.Issuer != ClaimsIdentity.DefaultIssuer)
            {
                issuer = jwt.Issuer;
            }
            else if (jwt.TryGetClaim(IssuerClaim, out var issClaim)
                && !string.IsNullOrWhiteSpace(issClaim.Value)
                && issClaim.Value != ClaimsIdentity.DefaultIssuer)
            {
                issuer = issClaim.Value;
            }
        }

        if (string.IsNullOrWhiteSpace(subject))
        {
            var sub = user?.FindFirst(SubjectClaim)?.Value;
            if (!string.IsNullOrWhiteSpace(sub))
            {
                subject = sub;
            }
        }

        if (string.IsNullOrWhiteSpace(issuer))
        {
            var iss = user?.FindFirst(IssuerClaim)?.Value;
            if (!string.IsNullOrWhiteSpace(iss) && iss != ClaimsIdentity.DefaultIssuer)
            {
                issuer = iss;
            }
        }

        return !string.IsNullOrWhiteSpace(subject) && !string.IsNullOrWhiteSpace(issuer);
    }

    /// <inheritdoc cref="TryGet(SecurityToken?, ClaimsPrincipal?, out string, out string)"/>
    public static bool TryGet(ClaimsPrincipal? user, out string subject, out string issuer) =>
        TryGet(token: null, user, out subject, out issuer);

    /// <inheritdoc cref="TryGet(SecurityToken?, ClaimsPrincipal?, out string, out string)"/>
    public static bool TryGet(TokenValidationResult? validated, out string subject, out string issuer)
    {
        if (validated is null)
        {
            subject = "";
            issuer = "";
            return false;
        }

        var user = validated.ClaimsIdentity is null ? null : new ClaimsPrincipal(validated.ClaimsIdentity);
        return TryGet(validated.SecurityToken, user, out subject, out issuer);
    }

    /// <summary>Returns <c>issuer|subject</c> from the JWT <c>iss</c> and <c>sub</c> claims, or null when either is missing.</summary>
    public static string? IssuerAndSubject(ClaimsPrincipal? user) =>
        TryGet(user, out var subject, out var issuer) ? $"{issuer}|{subject}" : null;
}
