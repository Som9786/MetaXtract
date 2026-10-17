using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MetaXtract.Api.Configuration;
using MetaXtract.Api.Security;
using Xunit;

namespace MetaXtract.Api.Tests;

public class SignInServiceTests
{
    private readonly FakeTime _time = new();
    private readonly SecurityOptions _options = new() { UserName = "admin", Password = "Admin-pass-1" };

    private SignInService NewService() => new(new StaticMonitor(_options), NullLogger<SignInService>.Instance, _time);

    [Fact]
    public void Correct_user_name_and_password_sign_in()
    {
        var service = NewService();

        Assert.Equal(SignInStatus.Success, service.SignIn("admin", "Admin-pass-1").Status);
        Assert.Equal(SignInStatus.Success, service.SignIn(" ADMIN ", "Admin-pass-1").Status);
    }

    [Theory]
    [InlineData("admin", "wrong")]
    [InlineData("admin", "admin-pass-1")]
    [InlineData("other", "Admin-pass-1")]
    [InlineData("admin", "")]
    public void Wrong_credentials_are_refused(string userName, string password) =>
        Assert.Equal(SignInStatus.Failed, NewService().SignIn(userName, password).Status);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Empty_password_setting_disables_sign_in(string? password)
    {
        _options.Password = password;
        var service = NewService();

        Assert.False(service.IsConfigured);
        Assert.Equal(SignInStatus.NotConfigured, service.SignIn("admin", "").Status);
    }

    [Fact]
    public void Repeated_wrong_passwords_lock_sign_in_for_a_while()
    {
        var service = NewService();

        for (var i = 1; i < SignInService.MaxFailedAttempts; i++)
            Assert.Equal(SignInStatus.Failed, service.SignIn("admin", "wrong").Status);
        Assert.Equal(SignInStatus.LockedOut, service.SignIn("admin", "wrong").Status);
        Assert.Equal(SignInStatus.LockedOut, service.SignIn("admin", "Admin-pass-1").Status);

        _time.Advance(SignInService.LockoutDuration + TimeSpan.FromSeconds(1));
        Assert.Equal(SignInStatus.Success, service.SignIn("admin", "Admin-pass-1").Status);
    }

    [Fact]
    public void Changing_the_password_changes_the_session_stamp()
    {
        var service = NewService();
        var before = service.Stamp;

        _options.Password = "Another-pass-2";

        Assert.NotEqual(before, service.Stamp);
        Assert.DoesNotContain("Another-pass-2", service.Stamp);
    }

    private sealed class StaticMonitor(SecurityOptions value) : IOptionsMonitor<SecurityOptions>
    {
        public SecurityOptions CurrentValue => value;
        public SecurityOptions Get(string? name) => value;
        public IDisposable? OnChange(Action<SecurityOptions, string?> listener) => null;
    }

    private sealed class FakeTime : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan by) => _now += by;
    }
}
