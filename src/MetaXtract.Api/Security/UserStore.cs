using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using MetaXtract.Api.Configuration;
using MetaXtract.Api.Storage;

namespace MetaXtract.Api.Security;

/// <summary>One account as stored in the users file. The password is only kept as a salted PBKDF2 hash.</summary>
public sealed class StoredUser
{
    public string UserName { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    /// <summary>Changes with the password; sessions carrying an older stamp are rejected.</summary>
    public string SecurityStamp { get; set; } = "";
    public List<string> Roles { get; set; } = [];
    public DateTime CreatedUtc { get; set; }
}

/// <summary>Account details safe to return to the UI (no hash, no stamp).</summary>
public sealed record UserInfo(string UserName, IReadOnlyList<string> Roles, DateTime CreatedUtc);

public enum SignInStatus { Success, Failed, LockedOut }

public sealed record SignInResult(SignInStatus Status, StoredUser? User = null, TimeSpan? RetryAfter = null);

/// <summary>Raised for invalid input or a disallowed change; the message is safe to show to the user.</summary>
public sealed class UserStoreException(string message) : Exception(message);

/// <summary>
/// File-backed accounts for the sign-in page. Passwords are hashed with ASP.NET Core Identity's
/// <see cref="PasswordHasher{TUser}"/> (PBKDF2, random salt). Writes are atomic; repeated wrong
/// passwords lock that user name for a while.
/// </summary>
public sealed partial class UserStore
{
    public const int MinPasswordLength = 8;
    public const int MaxFailedAttempts = 5;
    public static readonly TimeSpan LockoutDuration = TimeSpan.FromMinutes(5);

    private readonly PasswordHasher<StoredUser> _hasher = new();
    private readonly ILogger<UserStore> _logger;
    private readonly TimeProvider _time;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, (int Failures, DateTimeOffset LockedUntil)> _failures = new(StringComparer.OrdinalIgnoreCase);
    private readonly string _dummyHash;
    private (DateTime LastWriteUtc, List<StoredUser> Users)? _cache;

    public UserStore(IOptions<SecurityOptions> options, IHostEnvironment environment, ILogger<UserStore> logger, TimeProvider? time = null)
    {
        _logger = logger;
        _time = time ?? TimeProvider.System;
        FilePath = Path.GetFullPath(Path.Combine(environment.ContentRootPath, options.Value.UsersFile));
        // Verifying against a dummy hash for unknown user names keeps response times alike.
        _dummyHash = _hasher.HashPassword(new StoredUser(), Guid.NewGuid().ToString());
    }

    public string FilePath { get; }

    public bool HasUsers
    {
        get { lock (_gate) return Load().Count > 0; }
    }

    public IReadOnlyList<UserInfo> List()
    {
        lock (_gate)
            return Load().OrderBy(u => u.UserName, StringComparer.OrdinalIgnoreCase).Select(ToInfo).ToList();
    }

    public StoredUser? Find(string userName)
    {
        lock (_gate)
            return Load().FirstOrDefault(u => string.Equals(u.UserName, userName, StringComparison.OrdinalIgnoreCase));
    }

    public SignInResult SignIn(string userName, string password)
    {
        lock (_gate)
        {
            var now = _time.GetUtcNow();
            if (_failures.TryGetValue(userName, out var f) && f.LockedUntil > now)
                return new SignInResult(SignInStatus.LockedOut, RetryAfter: f.LockedUntil - now);

            var users = Load();
            var user = users.FirstOrDefault(u => string.Equals(u.UserName, userName, StringComparison.OrdinalIgnoreCase));
            var result = _hasher.VerifyHashedPassword(user ?? new StoredUser(), user?.PasswordHash ?? _dummyHash, password ?? "");
            if (user is null || result == PasswordVerificationResult.Failed)
            {
                var failures = (_failures.TryGetValue(userName, out f) ? f.Failures : 0) + 1;
                var lockedUntil = failures >= MaxFailedAttempts ? now + LockoutDuration : DateTimeOffset.MinValue;
                _failures[userName] = (failures >= MaxFailedAttempts ? 0 : failures, lockedUntil);
                _logger.LogWarning("Failed sign-in for {UserName} (attempt {Attempt})", userName, failures);
                return lockedUntil > now
                    ? new SignInResult(SignInStatus.LockedOut, RetryAfter: LockoutDuration)
                    : new SignInResult(SignInStatus.Failed);
            }

            _failures.Remove(userName);
            if (result == PasswordVerificationResult.SuccessRehashNeeded)
            {
                user.PasswordHash = _hasher.HashPassword(user, password!);
                Save(users);
            }
            return new SignInResult(SignInStatus.Success, user);
        }
    }

    /// <summary>Creates the first account (all roles). Only allowed while no account exists.</summary>
    public StoredUser CreateFirst(string userName, string password)
    {
        lock (_gate)
        {
            if (Load().Count > 0)
                throw new UserStoreException("An account already exists. Sign in instead.");
            return AddLocked(userName, password, AuthPolicies.AllRoles);
        }
    }

    public StoredUser Add(string userName, string password, IEnumerable<string> roles)
    {
        lock (_gate)
            return AddLocked(userName, password, roles);
    }

    public void Remove(string userName, string currentUser)
    {
        lock (_gate)
        {
            var users = Load();
            var user = users.FirstOrDefault(u => string.Equals(u.UserName, userName, StringComparison.OrdinalIgnoreCase))
                       ?? throw new UserStoreException($"User '{userName}' does not exist.");
            if (string.Equals(user.UserName, currentUser, StringComparison.OrdinalIgnoreCase))
                throw new UserStoreException("You cannot remove your own account.");
            if (IsLastAdmin(users, user))
                throw new UserStoreException("You cannot remove the last account that can manage users.");
            users.Remove(user);
            Save(users);
            _logger.LogInformation("Removed user {UserName}", user.UserName);
        }
    }

    /// <summary>Sets a new password. With <paramref name="currentPassword"/> the old one must match (own password change).</summary>
    public void SetPassword(string userName, string newPassword, string? currentPassword = null)
    {
        lock (_gate)
        {
            var users = Load();
            var user = users.FirstOrDefault(u => string.Equals(u.UserName, userName, StringComparison.OrdinalIgnoreCase))
                       ?? throw new UserStoreException($"User '{userName}' does not exist.");
            if (currentPassword is not null
                && _hasher.VerifyHashedPassword(user, user.PasswordHash, currentPassword) == PasswordVerificationResult.Failed)
                throw new UserStoreException("Your current password is not correct.");
            ValidatePassword(newPassword);
            user.PasswordHash = _hasher.HashPassword(user, newPassword);
            user.SecurityStamp = NewStamp();
            Save(users);
            _failures.Remove(user.UserName);
            _logger.LogInformation("Password changed for {UserName}", user.UserName);
        }
    }

    public static UserInfo ToInfo(StoredUser u) => new(u.UserName, u.Roles, u.CreatedUtc);

    private StoredUser AddLocked(string userName, string password, IEnumerable<string> roles)
    {
        userName = (userName ?? "").Trim();
        if (!UserNamePattern().IsMatch(userName))
            throw new UserStoreException("User names are 2–64 characters: letters, digits and . _ - @ \\");
        ValidatePassword(password);
        var roleList = roles.Distinct(StringComparer.Ordinal).ToList();
        if (roleList.FirstOrDefault(r => !AuthPolicies.AllRoles.Contains(r)) is { } unknown)
            throw new UserStoreException($"Unknown permission '{unknown}'.");

        var users = Load();
        if (users.Any(u => string.Equals(u.UserName, userName, StringComparison.OrdinalIgnoreCase)))
            throw new UserStoreException($"User '{userName}' already exists.");

        var user = new StoredUser
        {
            UserName = userName,
            Roles = roleList,
            SecurityStamp = NewStamp(),
            CreatedUtc = _time.GetUtcNow().UtcDateTime,
        };
        user.PasswordHash = _hasher.HashPassword(user, password);
        users.Add(user);
        Save(users);
        _logger.LogInformation("Created user {UserName} with {Roles}", user.UserName, string.Join(", ", roleList));
        return user;
    }

    private static void ValidatePassword(string? password)
    {
        if (string.IsNullOrEmpty(password) || password.Length < MinPasswordLength)
            throw new UserStoreException($"Passwords need at least {MinPasswordLength} characters.");
        if (password.Length > 256)
            throw new UserStoreException("Passwords can have at most 256 characters.");
    }

    private static bool IsLastAdmin(List<StoredUser> users, StoredUser user) =>
        user.Roles.Contains(AuthPolicies.AdminRole)
        && users.Count(u => u.Roles.Contains(AuthPolicies.AdminRole)) == 1;

    private static string NewStamp() => Guid.NewGuid().ToString("N");

    // Caller holds _gate. Re-reads the file when it changed on disk (for example restored from a backup).
    private List<StoredUser> Load()
    {
        if (!File.Exists(FilePath))
        {
            _cache = null;
            return [];
        }
        var lastWrite = File.GetLastWriteTimeUtc(FilePath);
        if (_cache is { } cached && cached.LastWriteUtc == lastWrite)
            return cached.Users;
        try
        {
            var users = JsonSerializer.Deserialize<List<StoredUser>>(File.ReadAllText(FilePath), JsonDefaults.Options) ?? [];
            _cache = (lastWrite, users);
            return users;
        }
        catch (JsonException ex)
        {
            // Fail closed: a damaged file must not reopen first-run setup.
            throw new InvalidOperationException($"The users file '{FilePath}' is not valid JSON. Restore it from a backup or delete it to start over.", ex);
        }
    }

    private void Save(List<StoredUser> users)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var temp = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(users, JsonDefaults.Options));
        File.Move(temp, FilePath, overwrite: true);
        _cache = (File.GetLastWriteTimeUtc(FilePath), users);
    }

    [GeneratedRegex(@"^[\p{L}\p{N}._@\\-]{2,64}$")]
    private static partial Regex UserNamePattern();
}
