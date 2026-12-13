using System.Security.Claims;

namespace WopiHost.Abstractions;

/// <summary>
/// Represents the outcome of <see cref="IWopiAccessTokenService.ValidateAsync(string, System.Threading.CancellationToken)"/>:
/// either <see cref="Valid"/> or <see cref="Invalid"/>.
/// </summary>
/// <remarks>
/// The hierarchy is closed, so a <see langword="switch"/> over <see cref="Valid"/> and
/// <see cref="Invalid"/> is exhaustive without a discard arm.
/// </remarks>
public closed record WopiAccessTokenValidationResult
{
    /// <summary>The token validated successfully.</summary>
    /// <param name="Principal">
    /// Principal reconstructed from the token's claims, including
    /// <see cref="WopiClaimTypes.ResourceId"/>, <see cref="WopiClaimTypes.FilePermissions"/>,
    /// and <see cref="WopiClaimTypes.ContainerPermissions"/>.
    /// </param>
    public sealed record Valid(ClaimsPrincipal Principal) : WopiAccessTokenValidationResult;

    /// <summary>The token failed to validate.</summary>
    /// <param name="FailureReason">Human-readable reason, such as expiry, a signature mismatch or a malformed token.</param>
    public sealed record Invalid(string FailureReason) : WopiAccessTokenValidationResult;

    /// <summary>Creates a successful validation result.</summary>
    /// <param name="principal">The principal reconstructed from the token's claims.</param>
    /// <returns>A <see cref="Valid"/> result carrying <paramref name="principal"/>.</returns>
    public static WopiAccessTokenValidationResult Success(ClaimsPrincipal principal) => new Valid(principal);

    /// <summary>Creates a failed validation result.</summary>
    /// <param name="reason">A human-readable reason the token failed to validate.</param>
    /// <returns>An <see cref="Invalid"/> result carrying <paramref name="reason"/>.</returns>
    public static WopiAccessTokenValidationResult Failure(string reason) => new Invalid(reason);
}
