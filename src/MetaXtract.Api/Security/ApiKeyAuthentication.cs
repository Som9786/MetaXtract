using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using MetaXtract.Api.Configuration;

namespace MetaXtract.Api.Security;

public static class AuthPolicies
{
    public const string Scheme = "ApiKey";
    public const string HeaderName = "X-API-Key";

    public const string Generate = "MetaXtract.Generate";
    public const string ReadData = "MetaXtract.ReadData";
    public const string ReadMetadata = "MetaXtract.ReadMetadata";

    public const string GeneratorRole = "MetaXtract.Generator";
    public const string DataReaderRole = "MetaXtract.DataReader";
    public const string MetadataReaderRole = "MetaXtract.MetadataReader";
}

/// <summary>
/// Validates the X-API-Key header against keys configured in Security:ApiKeys (supplied through
/// user-secrets or environment variables). Comparison is constant-time on SHA-256 digests.
/// With no keys configured every protected endpoint is denied (fail closed).
/// </summary>
public sealed class ApiKeyAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory loggerFactory,
    UrlEncoder encoder,
    IOptionsMonitor<SecurityOptions> security)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, loggerFactory, encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue(AuthPolicies.HeaderName, out var values) || string.IsNullOrWhiteSpace(values.ToString()))
            return Task.FromResult(AuthenticateResult.NoResult());

        var presented = SHA256.HashData(Encoding.UTF8.GetBytes(values.ToString()));
        foreach (var entry in security.CurrentValue.ApiKeys)
        {
            var expected = ExpectedDigest(entry);
            if (expected is null || !CryptographicOperations.FixedTimeEquals(presented, expected))
                continue;

            var claims = new List<Claim> { new(ClaimTypes.Name, string.IsNullOrEmpty(entry.Name) ? "api-key" : entry.Name) };
            claims.AddRange(entry.Roles.Select(r => new Claim(ClaimTypes.Role, r)));
            var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme.Name));
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name)));
        }

        Logger.LogWarning("Rejected request with an invalid API key from {RemoteIp}", Context.Connection.RemoteIpAddress);
        return Task.FromResult(AuthenticateResult.Fail("Invalid API key."));
    }

    private static byte[]? ExpectedDigest(ApiKeyEntry entry)
    {
        if (!string.IsNullOrWhiteSpace(entry.KeySha256))
        {
            try { return Convert.FromHexString(entry.KeySha256.Trim()); }
            catch (FormatException) { return null; }
        }
        return string.IsNullOrEmpty(entry.Key) ? null : SHA256.HashData(Encoding.UTF8.GetBytes(entry.Key));
    }
}
