using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using MetaXtract.Api.Configuration;
using MetaXtract.Api.Security;
using Xunit;

namespace MetaXtract.Api.Tests;

public sealed class UserStoreTests : IDisposable
{
    private const string Password = "correct horse battery";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "metaxtract-users-" + Guid.NewGuid().ToString("N"));
    private readonly FakeTime _time = new();

    private UserStore NewStore() => new(
        Microsoft.Extensions.Options.Options.Create(new SecurityOptions { UsersFile = "users.json" }),
        new TestEnvironment(_root), NullLogger<UserStore>.Instance, _time);

    [Fact]
    public void First_account_gets_every_role_and_setup_closes()
    {
        var store = NewStore();
        Assert.False(store.HasUsers);

        var admin = store.CreateFirst("admin", Password);

        Assert.True(store.HasUsers);
        Assert.Equal(AuthPolicies.AllRoles.Order(), admin.Roles.Order());
        Assert.Throws<UserStoreException>(() => store.CreateFirst("second", Password));
    }

    [Fact]
    public void Password_is_stored_only_as_a_hash()
    {
        NewStore().CreateFirst("admin", Password);

        var file = File.ReadAllText(Path.Combine(_root, "users.json"));
        Assert.DoesNotContain(Password, file);
        Assert.Contains("passwordHash", file);
    }

    [Fact]
    public void Sign_in_checks_the_password_and_ignores_user_name_case()
    {
        var store = NewStore();
        store.CreateFirst("Admin", Password);

        Assert.Equal(SignInStatus.Success, store.SignIn("admin", Password).Status);
        Assert.Equal(SignInStatus.Failed, store.SignIn("admin", "wrong password").Status);
        Assert.Equal(SignInStatus.Failed, store.SignIn("nobody", Password).Status);
    }

    [Fact]
    public void Accounts_survive_a_restart()
    {
        NewStore().CreateFirst("admin", Password);

        Assert.Equal(SignInStatus.Success, NewStore().SignIn("admin", Password).Status);
    }

    [Fact]
    public void Repeated_wrong_passwords_lock_the_user_name_for_a_while()
    {
        var store = NewStore();
        store.CreateFirst("admin", Password);

        for (var i = 1; i < UserStore.MaxFailedAttempts; i++)
            Assert.Equal(SignInStatus.Failed, store.SignIn("admin", "wrong").Status);
        Assert.Equal(SignInStatus.LockedOut, store.SignIn("admin", "wrong").Status);
        Assert.Equal(SignInStatus.LockedOut, store.SignIn("admin", Password).Status);

        _time.Advance(UserStore.LockoutDuration + TimeSpan.FromSeconds(1));
        Assert.Equal(SignInStatus.Success, store.SignIn("admin", Password).Status);
    }

    [Fact]
    public void Changing_the_password_needs_the_current_one_and_renews_the_stamp()
    {
        var store = NewStore();
        var stamp = store.CreateFirst("admin", Password).SecurityStamp;

        Assert.Throws<UserStoreException>(() => store.SetPassword("admin", "new password 1", "wrong current"));
        store.SetPassword("admin", "new password 1", Password);

        Assert.Equal(SignInStatus.Failed, store.SignIn("admin", Password).Status);
        Assert.Equal(SignInStatus.Success, store.SignIn("admin", "new password 1").Status);
        Assert.NotEqual(stamp, store.Find("admin")!.SecurityStamp);
    }

    [Theory]
    [InlineData("a", Password)]
    [InlineData("has space", Password)]
    [InlineData("ok-name", "short")]
    public void Invalid_user_names_and_short_passwords_are_rejected(string userName, string password)
    {
        var store = NewStore();
        store.CreateFirst("admin", Password);

        Assert.Throws<UserStoreException>(() => store.Add(userName, password, [AuthPolicies.GeneratorRole]));
    }

    [Fact]
    public void Duplicate_user_names_are_rejected()
    {
        var store = NewStore();
        store.CreateFirst("admin", Password);

        Assert.Throws<UserStoreException>(() => store.Add("ADMIN", Password, []));
    }

    [Fact]
    public void Users_cannot_remove_themselves_or_the_last_admin()
    {
        var store = NewStore();
        store.CreateFirst("admin", Password);
        store.Add("analyst", Password, [AuthPolicies.GeneratorRole]);

        Assert.Throws<UserStoreException>(() => store.Remove("admin", currentUser: "admin"));
        Assert.Throws<UserStoreException>(() => store.Remove("admin", currentUser: "analyst"));

        store.Remove("analyst", currentUser: "admin");
        Assert.Null(store.Find("analyst"));
    }

    [Fact]
    public void Unknown_permissions_are_rejected()
    {
        var store = NewStore();
        store.CreateFirst("admin", Password);

        Assert.Throws<UserStoreException>(() => store.Add("analyst", Password, ["Everything"]));
    }

    [Fact]
    public void A_damaged_users_file_does_not_reopen_setup()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "users.json"), "{ not json");

        Assert.Throws<InvalidOperationException>(() => NewStore().HasUsers);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private sealed class FakeTime : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan by) => _now += by;
    }

    private sealed class TestEnvironment(string root) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Test";
        public string ApplicationName { get; set; } = "MetaXtract.Api";
        public string ContentRootPath { get; set; } = root;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
