using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MetaXtract.Api.Security;

namespace MetaXtract.Api.Controllers;

public sealed record Credentials(string UserName, string Password);
public sealed record PasswordChange(string CurrentPassword, string NewPassword);
public sealed record NewUser(string UserName, string Password, bool CanGenerate, bool CanViewData, bool CanManageUsers);
public sealed record PasswordReset(string NewPassword);

/// <summary>Sign-in for the MetaXtract page (cookie session) and account management.</summary>
[ApiController]
[Route("api")]
[Produces("application/json")]
public sealed class AuthController(UserStore users) : ControllerBase
{
    /// <summary>Who is signed in, and whether the first account still has to be created.</summary>
    [HttpGet("auth/session")]
    [AllowAnonymous]
    public IActionResult Session()
    {
        var signedIn = User.Identity?.IsAuthenticated == true;
        return Ok(new
        {
            signedIn,
            userName = signedIn ? User.Identity!.Name : null,
            roles = signedIn ? User.FindAll(ClaimTypes.Role).Select(c => c.Value).ToArray() : [],
            setupRequired = !users.HasUsers,
        });
    }

    /// <summary>Creates the first account (all permissions) and signs it in. Only possible while no account exists.</summary>
    [HttpPost("auth/setup")]
    [AllowAnonymous]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Setup(Credentials body)
    {
        if (users.HasUsers)
            return Problem("An account already exists. Sign in instead.", statusCode: StatusCodes.Status409Conflict, title: "Already set up");
        try
        {
            await SignInAsync(users.CreateFirst(body.UserName, body.Password));
            return NoContent();
        }
        catch (UserStoreException ex)
        {
            return Invalid(ex);
        }
    }

    [HttpPost("auth/login")]
    [AllowAnonymous]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> Login(Credentials body)
    {
        var result = users.SignIn(body.UserName?.Trim() ?? "", body.Password ?? "");
        switch (result.Status)
        {
            case SignInStatus.Success:
                await SignInAsync(result.User!);
                return NoContent();
            case SignInStatus.LockedOut:
                var minutes = Math.Max(1, (int)Math.Ceiling(result.RetryAfter!.Value.TotalMinutes));
                return Problem($"Too many wrong passwords. Try again in {minutes} minute{(minutes == 1 ? "" : "s")}.",
                    statusCode: StatusCodes.Status429TooManyRequests, title: "Locked");
            default:
                return Problem("Wrong user name or password.", statusCode: StatusCodes.Status401Unauthorized, title: "Sign-in failed");
        }
    }

    [HttpPost("auth/logout")]
    [AllowAnonymous]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Logout()
    {
        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return NoContent();
    }

    /// <summary>Changes the signed-in user's own password. Other sessions of this account are signed out.</summary>
    [HttpPost("auth/password")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ChangePassword(PasswordChange body)
    {
        try
        {
            users.SetPassword(User.Identity!.Name!, body.NewPassword, body.CurrentPassword);
            await SignInAsync(users.Find(User.Identity!.Name!)!);
            return NoContent();
        }
        catch (UserStoreException ex)
        {
            return Invalid(ex);
        }
    }

    [HttpGet("users")]
    [Authorize(Policy = AuthPolicies.ManageUsers)]
    [ProducesResponseType<IReadOnlyList<UserInfo>>(StatusCodes.Status200OK)]
    public IActionResult ListUsers() => Ok(users.List());

    [HttpPost("users")]
    [Authorize(Policy = AuthPolicies.ManageUsers)]
    [ProducesResponseType<UserInfo>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public IActionResult AddUser(NewUser body)
    {
        var roles = new List<string>();
        if (body.CanManageUsers) roles.Add(AuthPolicies.AdminRole);
        if (body.CanGenerate) roles.Add(AuthPolicies.GeneratorRole);
        if (body.CanViewData) roles.Add(AuthPolicies.DataReaderRole);
        try
        {
            var user = users.Add(body.UserName, body.Password, roles);
            return StatusCode(StatusCodes.Status201Created, UserStore.ToInfo(user));
        }
        catch (UserStoreException ex)
        {
            return Invalid(ex);
        }
    }

    [HttpDelete("users/{userName}")]
    [Authorize(Policy = AuthPolicies.ManageUsers)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public IActionResult RemoveUser(string userName)
    {
        try
        {
            users.Remove(userName, User.Identity!.Name!);
            return NoContent();
        }
        catch (UserStoreException ex)
        {
            return Invalid(ex);
        }
    }

    /// <summary>Sets a new password for another user (for example after a forgotten password).</summary>
    [HttpPost("users/{userName}/password")]
    [Authorize(Policy = AuthPolicies.ManageUsers)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public IActionResult ResetPassword(string userName, PasswordReset body)
    {
        try
        {
            users.SetPassword(userName, body.NewPassword);
            return NoContent();
        }
        catch (UserStoreException ex)
        {
            return Invalid(ex);
        }
    }

    private Task SignInAsync(StoredUser user)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.Name, user.UserName),
            new(AuthPolicies.SecurityStampClaim, user.SecurityStamp),
        };
        claims.AddRange(user.Roles.Select(r => new Claim(ClaimTypes.Role, r)));
        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme));
        return HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, principal);
    }

    private ObjectResult Invalid(UserStoreException ex) =>
        Problem(ex.Message, statusCode: StatusCodes.Status400BadRequest, title: "Not saved");
}
