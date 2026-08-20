using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.Tokens;

namespace Hera.Auth;

public class JwtOptions
{
    public const string SectionName = "Jwt";

    public string? SigningKey { get; set; }
    public string Issuer { get; set; } = "hera";
    public string Audience { get; set; } = "hera-api";
    public int LifetimeMinutes { get; set; } = 60;
}

/// <summary>
/// Issues signed access tokens.
///
/// The signature is the whole point: without it a token is just a claim the client makes
/// about itself, and any caller can assert whichever user id they like. Every permission
/// decision downstream trusts the subject claim, so that trust has to be earned
/// cryptographically here.
/// </summary>
public class JwtTokenService
{
    private readonly JwtOptions _options;
    private readonly SymmetricSecurityKey _key;

    public JwtTokenService(IConfiguration configuration)
    {
        _options = new JwtOptions();
        configuration.GetSection(JwtOptions.SectionName).Bind(_options);

        var key = _options.SigningKey;

        if (string.IsNullOrWhiteSpace(key))
        {
            var environment = configuration["ASPNETCORE_ENVIRONMENT"] ?? "Production";
            if (!string.Equals(environment, "Development", StringComparison.OrdinalIgnoreCase))
            {
                // Falling back to a generated key outside development would silently
                // invalidate every token on restart and differ per instance.
                throw new InvalidOperationException(
                    "Jwt:SigningKey is not configured. Set it via configuration or the " +
                    "HERA_JWT_SIGNINGKEY environment variable before starting the API.");
            }

            key = DevelopmentKey.Value;
        }

        if (Encoding.UTF8.GetByteCount(key) < 32)
        {
            throw new InvalidOperationException(
                "Jwt:SigningKey must be at least 32 bytes for HMAC-SHA256.");
        }

        _key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(key));
    }

    /// <summary>
    /// A key generated once per process, used only when no key is configured in development.
    /// Tokens stop working across a restart, which is the intended nudge to configure one.
    /// </summary>
    private static readonly Lazy<string> DevelopmentKey = new(() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(48)));

    public TokenValidationParameters ValidationParameters => new()
    {
        ValidateIssuer = true,
        ValidateAudience = true,
        ValidateLifetime = true,
        ValidateIssuerSigningKey = true,
        ValidIssuer = _options.Issuer,
        ValidAudience = _options.Audience,
        IssuerSigningKey = _key,
        // Tokens are minted by this same service, so there is no clock skew to tolerate.
        ClockSkew = TimeSpan.FromSeconds(30)
    };

    public (string Token, DateTime ExpiresAt) Issue(Guid userId, string email, IEnumerable<string> roles)
    {
        var now = DateTime.UtcNow;
        var expires = now.AddMinutes(_options.LifetimeMinutes);

        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, userId.ToString()),
            new(JwtRegisteredClaimNames.Email, email),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString())
        };

        claims.AddRange(roles.Select(role => new Claim(ClaimTypes.Role, role)));

        var token = new JwtSecurityToken(
            issuer: _options.Issuer,
            audience: _options.Audience,
            claims: claims,
            notBefore: now,
            expires: expires,
            signingCredentials: new SigningCredentials(_key, SecurityAlgorithms.HmacSha256));

        return (new JwtSecurityTokenHandler().WriteToken(token), expires);
    }
}
