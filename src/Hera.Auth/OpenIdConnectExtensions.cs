using System.IdentityModel.Tokens.Jwt;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.Server.AspNetCore;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace Hera.Auth;

public static class OpenIdConnectExtensions
{
    public static IServiceCollection AddHeraAuth(this IServiceCollection services)
    {
        services.AddSingleton<JwtTokenService>();

        // Keep the "sub" claim as-is. The inbound mapper otherwise rewrites it to the
        // long WS-Federation nameidentifier URI, which quietly breaks lookups by "sub".
        JwtSecurityTokenHandler.DefaultInboundClaimTypeMap.Clear();

        services.AddAuthentication(options =>
        {
            options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
            options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
        })
        .AddJwtBearer(options =>
        {
            var tokenService = services.BuildServiceProvider().GetRequiredService<JwtTokenService>();
            options.TokenValidationParameters = tokenService.ValidationParameters;
            options.MapInboundClaims = false;
        });

        // OpenIddict stays configured for the eventual OAuth flows described in the plan.
        // It does not issue the tokens used by /auth/login today — see the note in
        // AuthController about consolidating onto one of the two.
        services.AddOpenIddict()
            .AddServer(options =>
            {
                options.SetAuthorizationEndpointUris("/connect/authorize");
                options.SetTokenEndpointUris("/connect/token");

                options.AllowClientCredentialsFlow()
                    .AllowPasswordFlow()
                    .AllowRefreshTokenFlow();

                options.RegisterScopes(Scopes.OpenId, Scopes.OfflineAccess);

                options.AddDevelopmentEncryptionCertificate()
                    .AddDevelopmentSigningCertificate();

                options.UseAspNetCore()
                    .EnableAuthorizationEndpointPassthrough()
                    .EnableTokenEndpointPassthrough();
            });

        return services;
    }
}
