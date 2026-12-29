using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using TimeManagementBackend.Config;
using TimeManagementBackend.Data;
using TimeManagementBackend.Models;
using TimeManagementBackend.Models.DTOs;
using TimeManagementBackend.Services;

namespace TimeManagementBackend.Controllers;

[ApiController]
[Route("api/[controller]")]
public class AuthController(
    UserManager<User> userManager,
    SignInManager<User> signInManager,
    JwtService jwtService,
    JwtConfig jwtConfig,
    ITokenBlacklistService blacklist,
    AppDbContext db,
    IEmailService email,
    IConfiguration configuration,
    ILogger<AuthController> logger) : ControllerBase
{
    private readonly UserManager<User> _userManager = userManager;
    private readonly SignInManager<User> _signInManager = signInManager;
    private readonly JwtService _jwtService = jwtService;
    private readonly ILogger<AuthController> _logger = logger;
    private readonly JwtConfig _jwtConfig = jwtConfig;
    private readonly ITokenBlacklistService _blacklist = blacklist;
    private readonly AppDbContext _db = db;
    private readonly IEmailService _email = email;
    private readonly string _appUrl = configuration["AppUrl"] ?? "http://localhost:5173";

    [HttpPost("login")]
    [EnableRateLimiting("login-limit")]
    public async Task<ActionResult<AuthResponseDto>> Login(LoginDto loginDto)
    {
        if (!ModelState.IsValid || string.IsNullOrEmpty(loginDto.Email) || string.IsNullOrEmpty(loginDto.Password))
            return BadRequest(new ErrorResponseDto { Message = "Email and password are required" });

        try
        {
            var user = await _userManager.FindByEmailAsync(loginDto.Email);

            if (user == null)
            {
                // As slow as checking a real password, so the answer doesn't tell which emails exist.
                _userManager.PasswordHasher.HashPassword(new User(), loginDto.Password);
                _logger.LogWarning("Login attempt with invalid email: {Email}", loginDto.Email);
                return Unauthorized(new ErrorResponseDto { Message = "Invalid email or password" });
            }

            var result = await _signInManager.CheckPasswordSignInAsync(user, loginDto.Password, false);

            if (!result.Succeeded)
            {
                _logger.LogWarning("Failed login attempt for user: {Email}", loginDto.Email);
                return Unauthorized(new ErrorResponseDto { Message = "Invalid email or password" });
            }

            if (user.IsDisabled)
            {
                _logger.LogWarning("Login attempt by disabled user: {Email}", loginDto.Email);
                return Unauthorized(new ErrorResponseDto { Message = "Your account has been disabled. Please contact your administrator.", Code = "ACCOUNT_DISABLED" });
            }

            _logger.LogInformation("User {Username} logged in successfully", user.UserName);

            var expiryMinutes = loginDto.RememberMe ? 60 * 24 * 90 : _jwtConfig.ExpiryInMinutes;
            var token = _jwtService.GenerateToken(user, expiryMinutes);
            SetAuthCookie(token, expiryMinutes);

            return Ok(new AuthResponseDto
            {
                Message = "Login successful",
                Email = user.Email ?? string.Empty,
                FullName = user.FullName,
                Roles = [user.Role.ToString()],
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error during login for {Email}", loginDto.Email);
            return StatusCode(500, new ErrorResponseDto { Message = "An error occurred during login" });
        }
    }

    [Authorize]
    [HttpGet("profile")]
    public async Task<ActionResult<UserDto>> GetCurrentUser()
    {
        try
        {
            var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);

            if (string.IsNullOrEmpty(userId))
                return Unauthorized(new ErrorResponseDto { Message = "User not authenticated" });

            var user = await _userManager.FindByIdAsync(userId);

            if (user == null)
                return NotFound(new ErrorResponseDto { Message = "User not found" });

            if (user.IsDisabled)
                return Unauthorized(new ErrorResponseDto { Message = "Your account has been disabled. Please contact your administrator.", Code = "ACCOUNT_DISABLED" });

            return Ok(new UserDto
            {
                Id = user.Id,
                Email = user.Email ?? string.Empty,
                FullName = user.FullName,
                UserName = user.UserName ?? string.Empty,
                Roles = [user.Role.ToString()]
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching current user");
            return StatusCode(500, new ErrorResponseDto { Message = "An error occurred while fetching user information" });
        }
    }

    [Authorize]
    [HttpPost("logout")]
    public IActionResult Logout()
    {
        var jti = User.FindFirstValue(JwtRegisteredClaimNames.Jti);
        var expClaim = User.FindFirstValue(JwtRegisteredClaimNames.Exp);

        if (jti != null && long.TryParse(expClaim, out var expUnix))
        {
            var expiry = DateTimeOffset.FromUnixTimeSeconds(expUnix).UtcDateTime;
            _blacklist.Revoke(jti, expiry);
        }

        Response.Cookies.Delete("access_token");
        return NoContent();
    }

    [HttpPost("forgot-password")]
    [EnableRateLimiting("login-limit")]
    public async Task<IActionResult> ForgotPassword(ForgotPasswordDto dto)
    {
        // Always return 204 — never reveal whether the email exists
        var user = await _userManager.FindByEmailAsync(dto.Email);
        if (user == null)
        {
            _logger.LogInformation("Forgot-password request for unknown email {Email}", dto.Email);
            return NoContent();
        }

        await CancelResetLinksAsync(user.Id);

        // Generate a cryptographically random token
        var rawToken = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48));
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rawToken)));

        _db.PasswordResetTokens.Add(new PasswordResetToken
        {
            UserId = user.Id,
            TokenHash = hash,
            ExpiresAt = DateTimeOffset.UtcNow.AddHours(1),
            Used = false,
        });
        await _db.SaveChangesAsync();

        var resetLink = $"{_appUrl}/reset-password?token={Uri.EscapeDataString(rawToken)}";
        // Not awaited: the wait, or an error from the mail server, would tell that the account exists.
        _ = SendQuietlyAsync(() => _email.SendPasswordResetEmailAsync(user.Email!, user.FullName, resetLink));

        return NoContent();
    }

    private Task CancelResetLinksAsync(string userId) =>
        _db.PasswordResetTokens.Where(t => t.UserId == userId && !t.Used)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.Used, true));

    private async Task SendQuietlyAsync(Func<Task> send)
    {
        // The email service logs what went wrong and for which kind of email.
        try { await send(); }
        catch (Exception ex) { _logger.LogWarning("An account email wasn't sent: {Reason}", ex.Message); }
    }

    [HttpPost("reset-password")]
    public async Task<IActionResult> ResetPassword(ResetPasswordDto dto)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(dto.Token)));

        var record = await _db.PasswordResetTokens
            .Include(t => t.User)
            .FirstOrDefaultAsync(t => t.TokenHash == hash && !t.Used && t.ExpiresAt > DateTimeOffset.UtcNow);

        if (record == null)
            return BadRequest(new ErrorResponseDto { Message = "This reset link is invalid or has expired.", Code = "INVALID_TOKEN" });

        var result = await _userManager.ResetPasswordAsync(
            record.User,
            await _userManager.GeneratePasswordResetTokenAsync(record.User),
            dto.NewPassword);

        if (!result.Succeeded)
            return BadRequest(new ErrorResponseDto { Message = string.Join(", ", result.Errors.Select(e => e.Description)) });

        record.Used = true;
        await _db.SaveChangesAsync();

        _logger.LogInformation("Password reset completed for user {UserId}", record.UserId);
        return NoContent();
    }

    private void SetAuthCookie(string token, int expiryMinutes)
    {
        var isDev = HttpContext.RequestServices
            .GetRequiredService<IWebHostEnvironment>().IsDevelopment();

        Response.Cookies.Append("access_token", token, new CookieOptions
        {
            HttpOnly = true,
            Secure = !isDev,
            SameSite = SameSiteMode.Lax,
            Expires = DateTimeOffset.UtcNow.AddMinutes(expiryMinutes)
        });
    }

    [Authorize]
    [HttpPut("profile")]
    [EnableRateLimiting("password-check-limit")]
    public async Task<ActionResult<UserDto>> UpdateProfile(UpdateProfileDto dto)
    {
        if (!ModelState.IsValid)
            return BadRequest(new ErrorResponseDto { Message = "Invalid profile data" });

        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        var user = await _userManager.FindByIdAsync(userId!);
        if (user == null)
            return NotFound(new ErrorResponseDto { Message = "User not found" });

        var oldEmail = user.Email!;
        var emailChanged = !string.Equals(oldEmail, dto.Email, StringComparison.OrdinalIgnoreCase);
        if (emailChanged)
        {
            // Password resets go to this address, so an unattended session isn't enough to change it.
            if (!await _userManager.CheckPasswordAsync(user, dto.CurrentPassword ?? string.Empty))
                return BadRequest(new ErrorResponseDto { Message = "Enter your current password to change your email address.", Code = "PASSWORD_REQUIRED" });

            var existing = await _userManager.FindByEmailAsync(dto.Email);
            if (existing != null)
                return Conflict(new ErrorResponseDto { Message = "Email is already in use", Code = "DUPLICATE_EMAIL" });

            user.Email = dto.Email;
            user.UserName = dto.Email;
            user.NormalizedEmail = dto.Email.ToUpperInvariant();
            user.NormalizedUserName = dto.Email.ToUpperInvariant();
        }

        user.FullName = dto.FullName;

        var result = await _userManager.UpdateAsync(user);
        if (!result.Succeeded)
        {
            _logger.LogWarning("Profile update failed for {UserId}: {Errors}", userId,
                string.Join(", ", result.Errors.Select(e => e.Description)));
            return BadRequest(new ErrorResponseDto { Message = string.Join(", ", result.Errors.Select(e => e.Description)) });
        }

        if (emailChanged)
        {
            // Ends the other sessions; this one continues with a new token until the same moment.
            await _userManager.UpdateSecurityStampAsync(user);
            await CancelResetLinksAsync(user.Id);
            var expires = DateTimeOffset.FromUnixTimeSeconds(long.Parse(User.FindFirstValue(JwtRegisteredClaimNames.Exp)!));
            var minutesLeft = Math.Max(1, (int)(expires - DateTimeOffset.UtcNow).TotalMinutes);
            SetAuthCookie(_jwtService.GenerateToken(user, minutesLeft), minutesLeft);
            _ = SendQuietlyAsync(() => _email.SendEmailChangedAsync(oldEmail, user.FullName, dto.Email));
        }

        return Ok(new UserDto
        {
            Id = user.Id,
            Email = user.Email ?? string.Empty,
            FullName = user.FullName,
            UserName = user.UserName ?? string.Empty,
            Roles = [user.Role.ToString()]
        });
    }

    [Authorize]
    [HttpPut("change-password")]
    [EnableRateLimiting("password-check-limit")]
    public async Task<IActionResult> ChangePassword(ChangePasswordDto dto)
    {
        if (!ModelState.IsValid)
            return BadRequest(new ErrorResponseDto { Message = "Invalid password data" });

        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        var user = await _userManager.FindByIdAsync(userId!);
        if (user == null)
            return NotFound(new ErrorResponseDto { Message = "User not found" });

        var result = await _userManager.ChangePasswordAsync(user, dto.CurrentPassword, dto.NewPassword);
        if (!result.Succeeded)
        {
            _logger.LogWarning("Password change failed for {UserId}: {Errors}", userId,
                string.Join(", ", result.Errors.Select(e => e.Description)));
            return BadRequest(new ErrorResponseDto { Message = string.Join(", ", result.Errors.Select(e => e.Description)) });
        }

        // A reset link that was still open would undo the change.
        await CancelResetLinksAsync(user.Id);

        // The new password ended every session, this one too: the user logs in again.
        Response.Cookies.Delete("access_token");
        return NoContent();
    }
}
