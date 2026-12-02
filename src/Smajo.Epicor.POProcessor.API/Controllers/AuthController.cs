using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using Smajo.Epicor.POProcessor.API.Contracts;
using Smajo.Epicor.POProcessor.API.Security;
using Smajo.Epicor.POProcessor.Application.Identity;

namespace Smajo.Epicor.POProcessor.API.Controllers;

/// <summary>
/// Registration, login, token refresh, logout and the caller's own account. Login and refresh return the access token
/// in the body and the refresh token as an HTTP-only, Secure cookie limited to <c>/api/auth</c>.
/// </summary>
[ApiController]
[Route("api/auth")]
[Produces("application/json")]
public sealed class AuthController : ControllerBase
{
    private readonly AuthenticationService _authentication;
    private readonly RefreshCookieOptions _cookie;

    public AuthController(AuthenticationService authentication, IOptions<RefreshCookieOptions> cookie)
    {
        _authentication = authentication;
        _cookie = cookie.Value;
    }

    /// <summary>Creates an account with the Viewer role (if self-registration is enabled).</summary>
    [HttpPost("register")]
    [AllowAnonymous]
    [EnableRateLimiting(SecuritySetup.AuthRateLimitPolicy)]
    [ProducesResponseType<UserResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<UserResponse>> Register(RegisterRequest request, CancellationToken cancellationToken)
    {
        var user = await _authentication.RegisterAsync(request.UserName, request.Email, request.DisplayName, request.Password, cancellationToken);
        return StatusCode(StatusCodes.Status201Created, UserResponse.From(user));
    }

    /// <summary>Signs in with user name or e-mail address and password.</summary>
    [HttpPost("login")]
    [AllowAnonymous]
    [EnableRateLimiting(SecuritySetup.AuthRateLimitPolicy)]
    [ProducesResponseType<SessionResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<SessionResponse>> Login(LoginRequest request, CancellationToken cancellationToken)
    {
        var session = await _authentication.LoginAsync(request.Login, request.Password, cancellationToken);
        return Ok(ToResponse(session));
    }

    /// <summary>Exchanges the refresh cookie for a new access token and a new refresh cookie.</summary>
    [HttpPost("refresh")]
    [AllowAnonymous]
    [EnableRateLimiting(SecuritySetup.AuthRateLimitPolicy)]
    [ProducesResponseType<SessionResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<SessionResponse>> Refresh(CancellationToken cancellationToken)
    {
        try
        {
            var session = await _authentication.RefreshAsync(Request.Cookies[_cookie.Name], cancellationToken);
            return Ok(ToResponse(session));
        }
        catch (IdentityException)
        {
            DeleteRefreshCookie();
            throw;
        }
    }

    /// <summary>Ends the current session (revokes the refresh cookie's token).</summary>
    [HttpPost("logout")]
    [AllowAnonymous]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Logout(CancellationToken cancellationToken)
    {
        await _authentication.LogoutAsync(Request.Cookies[_cookie.Name], cancellationToken);
        DeleteRefreshCookie();
        return NoContent();
    }

    /// <summary>The signed-in user's profile, roles and permissions.</summary>
    [HttpGet("me")]
    [ProducesResponseType<UserResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<UserResponse>> Me(CancellationToken cancellationToken) =>
        Ok(UserResponse.From(await _authentication.GetCurrentUserAsync(cancellationToken)));

    /// <summary>Changes the signed-in user's password and ends all of their sessions.</summary>
    [HttpPost("change-password")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> ChangePassword(ChangePasswordRequest request, CancellationToken cancellationToken)
    {
        await _authentication.ChangePasswordAsync(request.CurrentPassword, request.NewPassword, cancellationToken);
        DeleteRefreshCookie();
        return NoContent();
    }

    private SessionResponse ToResponse(AuthenticatedSession session)
    {
        Response.Cookies.Append(_cookie.Name, session.RefreshToken, CookieOptions(session.RefreshTokenExpiresAt));
        Response.Headers.CacheControl = "no-store";
        return new SessionResponse(session.AccessToken.Token, "Bearer", session.AccessToken.ExpiresAt, UserResponse.From(session.User));
    }

    private void DeleteRefreshCookie() => Response.Cookies.Delete(_cookie.Name, CookieOptions(expires: null));

    private CookieOptions CookieOptions(DateTimeOffset? expires) => new()
    {
        HttpOnly = true,
        Secure = true,
        SameSite = _cookie.SameSite,
        Path = _cookie.Path,
        Expires = expires,
        IsEssential = true,
    };
}
