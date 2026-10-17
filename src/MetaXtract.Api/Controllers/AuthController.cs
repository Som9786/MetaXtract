using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MetaXtract.Api.Security;

namespace MetaXtract.Api.Controllers;

public sealed record Credentials(string UserName, string Password);

/// <summary>Sign-in for the MetaXtract page with the account from Security:UserName / Security:Password.</summary>
[ApiController]
[Route("api/auth")]
[Produces("application/json")]
public sealed class AuthController(SignInService signIn) : ControllerBase
{
    /// <summary>Who is signed in, and whether a password is configured at all.</summary>
    [HttpGet("session")]
    [AllowAnonymous]
    public IActionResult Session()
    {
        var signedIn = User.Identity?.IsAuthenticated == true;
        return Ok(new
        {
            signedIn,
            userName = signedIn ? User.Identity!.Name : null,
            roles = signedIn ? User.FindAll(ClaimTypes.Role).Select(c => c.Value).ToArray() : [],
            configured = signIn.IsConfigured,
            passwordHint = signIn.PasswordHint,
        });
    }

    [HttpPost("login")]
    [AllowAnonymous]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Login(Credentials body)
    {
        var result = signIn.SignIn(body.UserName ?? "", body.Password ?? "");
        switch (result.Status)
        {
            case SignInStatus.Success:
                var claims = new List<Claim>
                {
                    new(ClaimTypes.Name, signIn.UserName),
                    new(AuthPolicies.SecurityStampClaim, signIn.Stamp),
                };
                claims.AddRange(AuthPolicies.AccountRoles.Select(r => new Claim(ClaimTypes.Role, r)));
                await HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme,
                    new ClaimsPrincipal(new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme)));
                return NoContent();
            case SignInStatus.LockedOut:
                var minutes = Math.Max(1, (int)Math.Ceiling(result.RetryAfter!.Value.TotalMinutes));
                return Problem($"Too many wrong passwords. Try again in {minutes} minute{(minutes == 1 ? "" : "s")}.",
                    statusCode: StatusCodes.Status429TooManyRequests, title: "Locked");
            case SignInStatus.NotConfigured:
                return Problem("No password is set. Set Security:Password in appsettings.json and restart MetaXtract.",
                    statusCode: StatusCodes.Status503ServiceUnavailable, title: "Sign-in not configured");
            default:
                return Problem("Wrong user name or password.", statusCode: StatusCodes.Status401Unauthorized, title: "Sign-in failed");
        }
    }

    [HttpPost("logout")]
    [AllowAnonymous]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Logout()
    {
        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return NoContent();
    }
}
