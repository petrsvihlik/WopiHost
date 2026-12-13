using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using WopiHost.Abstractions;

namespace WopiHost.Core.Security.Authentication;

/// <summary>
/// Provides the default <see cref="IWopiAccessTokenService"/> implementation, which issues signed JWTs
/// that bind a user to a single <c>(resource, permissions, lifetime)</c> tuple.
/// </summary>
/// <param name="options">The monitor for the signing, issuer, audience and lifetime settings.</param>
/// <param name="logger">The logger.</param>
/// <param name="timeProvider">The clock for token timestamps, or <see langword="null"/> to use <see cref="TimeProvider.System"/>.</param>
/// <remarks>
/// When neither <see cref="WopiSecurityOptions.SecurityKey"/> nor <see cref="WopiSecurityOptions.SigningKey"/>
/// is configured, tokens are signed with an ephemeral per-process random key (development only).
/// </remarks>
public partial class JwtAccessTokenService(
    IOptionsMonitor<WopiSecurityOptions> options,
    ILogger<JwtAccessTokenService> logger,
    TimeProvider? timeProvider = null) : IWopiAccessTokenService
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;
    // MapInboundClaims maps short JWT names back to long ClaimTypes.* on validation, so
    // downstream code (e.g. ClaimsPrincipal.FindFirst(ClaimTypes.NameIdentifier)) keeps working.
    private readonly JwtSecurityTokenHandler _handler = new() { MapInboundClaims = true };

    // Lazy<T> default is LazyThreadSafetyMode.ExecutionAndPublication: exactly one factory
    // invocation across all threads, the rest block on the result. A plain null-check +
    // assignment would race on first request, so concurrent first callers would each mint a
    // *different* random key and tokens signed during the race window would fail validation
    // under whichever key lost the publish. Field-initializer form keeps the factory cold until
    // first read so the production path (SecurityKey / SigningKey configured) never pays the
    // entropy cost.
    private readonly Lazy<SymmetricSecurityKey> _ephemeralDevKey = new(() =>
    {
        var keyBytes = RandomNumberGenerator.GetBytes(64);
        LogEphemeralSigningKey(logger);
        return new SymmetricSecurityKey(keyBytes);
    });

    /// <inheritdoc/>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is <see langword="null"/>.</exception>
    public Task<WopiAccessToken> IssueAsync(WopiAccessTokenRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var opts = options.CurrentValue;
        var now = _timeProvider.GetUtcNow();
        var lifetime = request.Lifetime ?? opts.DefaultTokenLifetime;
        var expires = now.Add(lifetime);

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, request.UserId),
            new(WopiClaimTypes.ResourceId, request.ResourceId),
            new(WopiClaimTypes.ResourceType, request.ResourceType.ToString()),
        };

        if (!string.IsNullOrEmpty(request.UserDisplayName))
        {
            claims.Add(new Claim(ClaimTypes.Name, request.UserDisplayName));
            claims.Add(new Claim(WopiClaimTypes.UserDisplayName, request.UserDisplayName));
        }
        if (!string.IsNullOrEmpty(request.UserEmail))
        {
            claims.Add(new Claim(ClaimTypes.Email, request.UserEmail));
        }

        // A token can carry both file and container permission claims independently.
        // Office (and the WOPI validator) reuse a single token to navigate file → ancestor
        // container → child operations, so callers can pre-authorize both surfaces in one shot.
        // The claim for the token's own resource type is always emitted, even as "None": an
        // absent claim makes DefaultWopiPermissionProvider fall back to the host defaults,
        // which would advertise rights the token was minted without.
        if (request.FilePermissions != WopiFilePermissions.None || request.ResourceType == WopiResourceType.File)
        {
            claims.Add(new Claim(WopiClaimTypes.FilePermissions, request.FilePermissions.ToString()));
        }
        if (request.ContainerPermissions != WopiContainerPermissions.None || request.ResourceType == WopiResourceType.Container)
        {
            claims.Add(new Claim(WopiClaimTypes.ContainerPermissions, request.ContainerPermissions.ToString()));
        }

        if (request.AdditionalClaims is not null)
        {
            foreach (var (type, value) in request.AdditionalClaims)
            {
                claims.Add(new Claim(type, value));
            }
        }

        var descriptor = new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity(claims),
            IssuedAt = now.UtcDateTime,
            NotBefore = now.UtcDateTime,
            Expires = expires.UtcDateTime,
            Issuer = opts.Issuer,
            Audience = opts.Audience,
            SigningCredentials = new SigningCredentials(GetSigningKey(opts), opts.SigningAlgorithm),
        };

        var token = _handler.CreateToken(descriptor);
        var tokenString = _handler.WriteToken(token);
        LogAccessTokenIssued(
            logger,
            request.UserId,
            request.ResourceType,
            request.ResourceId,
            request.FilePermissions,
            request.ContainerPermissions,
            expires);
        return Task.FromResult(new WopiAccessToken(tokenString, expires));
    }

    /// <inheritdoc/>
    public Task<WopiAccessTokenValidationResult> ValidateAsync(string token, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return Task.FromResult(WopiAccessTokenValidationResult.Failure("Token is empty."));
        }

        var opts = options.CurrentValue;
        var validationKeys = new List<SecurityKey> { GetSigningKey(opts) };
        foreach (var extraKey in opts.AdditionalValidationKeys)
        {
            validationKeys.Add(new SymmetricSecurityKey(extraKey));
        }

        var parameters = new TokenValidationParameters
        {
            ValidateIssuerSigningKey = true,
            IssuerSigningKeys = validationKeys,
            ValidateLifetime = true,
            ValidateIssuer = !string.IsNullOrEmpty(opts.Issuer),
            ValidIssuer = opts.Issuer,
            ValidateAudience = !string.IsNullOrEmpty(opts.Audience),
            ValidAudience = opts.Audience,
            ClockSkew = opts.ClockSkew,
            NameClaimType = ClaimTypes.NameIdentifier,
        };

        try
        {
            var principal = _handler.ValidateToken(token, parameters, out _);
            return Task.FromResult(WopiAccessTokenValidationResult.Success(principal));
        }
        catch (Exception ex) when (ex is SecurityTokenException or ArgumentException or System.Text.Json.JsonException or FormatException)
        {
            // Catch the full surface of "this isn't a valid token" exceptions JwtSecurityTokenHandler can throw
            // so the auth pipeline returns 401, not 500. SecurityTokenException covers most cases (expiry,
            // signature, audience). Malformed inputs throw ArgumentException, base64 decode errors throw
            // FormatException, and structurally-broken JWT JSON throws JsonException.
            LogAccessTokenRejected(logger, ex, ex.Message);
            return Task.FromResult(WopiAccessTokenValidationResult.Failure(ex.Message));
        }
    }

    private SecurityKey GetSigningKey(WopiSecurityOptions opts)
    {
        if (opts.SecurityKey is not null)
        {
            return opts.SecurityKey;
        }
        if (opts.SigningKey is { Length: > 0 })
        {
            return new SymmetricSecurityKey(opts.SigningKey);
        }
        // No key configured: hand out the lazily-materialized per-process random key. The Lazy
        // value-factory logs the loud-development-only warning the first time it runs.
        return _ephemeralDevKey.Value;
    }

    /// <summary>
    /// Converts an arbitrary string secret to a key suitable for HMAC-SHA256.
    /// </summary>
    /// <param name="secret">The secret to convert.</param>
    /// <returns>The UTF-8 bytes of <paramref name="secret"/>, zero-padded on the right to the 32-byte (256-bit) minimum.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="secret"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="secret"/> is empty.</exception>
    public static byte[] DeriveHmacKey(string secret)
    {
        ArgumentException.ThrowIfNullOrEmpty(secret);
        var raw = System.Text.Encoding.UTF8.GetBytes(secret);
        if (raw.Length >= 32)
        {
            return raw;
        }
        var padded = new byte[32];
        Array.Copy(raw, padded, raw.Length);
        return padded;
    }
}
