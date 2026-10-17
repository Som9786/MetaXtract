using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using MetaXtract.Api.Configuration;

namespace MetaXtract.Api.Security;

public enum SignInStatus { Success, Failed, LockedOut, NotConfigured }

public sealed record SignInResult(SignInStatus Status, TimeSpan? RetryAfter = null);

/// <summary>
/// Checks the single account from Security:UserName / Security:Password (re-read when appsettings.json
/// changes). Comparison is constant-time; repeated wrong passwords lock sign-in for a while.
/// </summary>
public sealed class SignInService(IOptionsMonitor<SecurityOptions> options, ILogger<SignInService> logger, TimeProvider? time = null)
{
    public const int MaxFailedAttempts = 5;
    public static readonly TimeSpan LockoutDuration = TimeSpan.FromMinutes(5);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Lock _gate = new();
    private int _failures;
    private DateTimeOffset _lockedUntil = DateTimeOffset.MinValue;

    public bool IsConfigured => !string.IsNullOrEmpty(options.CurrentValue.Password);

    public string UserName => options.CurrentValue.UserName;

    public string? PasswordHint =>
        string.IsNullOrWhiteSpace(options.CurrentValue.PasswordHint) ? null : options.CurrentValue.PasswordHint;

    /// <summary>Changes whenever the configured user name or password changes, which ends existing sessions.</summary>
    public string Stamp
    {
        get
        {
            var o = options.CurrentValue;
            var digest = SHA256.HashData(Encoding.UTF8.GetBytes(o.UserName.ToUpperInvariant() + "\n" + o.Password));
            return Convert.ToHexString(digest, 0, 16);
        }
    }

    public SignInResult SignIn(string userName, string password)
    {
        var o = options.CurrentValue;
        if (string.IsNullOrEmpty(o.Password))
            return new SignInResult(SignInStatus.NotConfigured);

        lock (_gate)
        {
            var now = _time.GetUtcNow();
            if (_lockedUntil > now)
                return new SignInResult(SignInStatus.LockedOut, _lockedUntil - now);

            var nameOk = string.Equals(userName?.Trim(), o.UserName, StringComparison.OrdinalIgnoreCase);
            var passwordOk = CryptographicOperations.FixedTimeEquals(
                SHA256.HashData(Encoding.UTF8.GetBytes(password ?? "")),
                SHA256.HashData(Encoding.UTF8.GetBytes(o.Password)));
            if (nameOk && passwordOk)
            {
                _failures = 0;
                return new SignInResult(SignInStatus.Success);
            }

            _failures++;
            logger.LogWarning("Failed sign-in for {UserName} (attempt {Attempt})", userName, _failures);
            if (_failures < MaxFailedAttempts)
                return new SignInResult(SignInStatus.Failed);

            _failures = 0;
            _lockedUntil = now + LockoutDuration;
            return new SignInResult(SignInStatus.LockedOut, LockoutDuration);
        }
    }
}
