using System.Globalization;
using Core.Defense;
using Core.Defense.Lockout;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using WebApp.DTOs;

namespace WebApp.Controllers;

public enum LoginOutcome
{
    Success,
    UnknownUser,
    WrongPassword
}

[ApiController]
[Route("api/auth")]
public sealed class AuthController(
    UserManager<IdentityUser> userManager,
    SignInManager<IdentityUser> signInManager,
    IPasswordHasher<IdentityUser> passwordHasher,
    IDefensePipeline defensePipeline,
    IEnumerable<IDefenseOutcomeSink> outcomeSinks,
    ILogger<AuthController> logger) : ControllerBase
{
    private const string InvalidCredentialsMessage = "Invalid username or password.";
    private const string BlockedMessage = "Too many requests. Try again later.";

    // Hash of a throwaway password: for unknown users we verify against it,
    // so the response time does not reveal whether the username exists.
    private static readonly string DummyHash =
        new PasswordHasher<IdentityUser>().HashPassword(new IdentityUser(), Guid.NewGuid().ToString());

    [HttpPost("login")]
    public async Task<IActionResult> Login([FromBody] LoginRequest request)
    {
        var ipAddress = HttpContext.Connection.RemoteIpAddress;
        var sourceIp = ipAddress?.ToString() ?? "unknown";
        var context = new DefenseContext(request.Username, ipAddress);

        var defense = await defensePipeline.EvaluateAsync(context, HttpContext.RequestAborted);

        if (!defense.IsAllowed)
        {
            logger.LogWarning(
                "Login attempt for {Username} from {SourceIp} blocked by {BlockedBy}: {Reason}",
                request.Username, sourceIp, defense.BlockedBy, defense.Reason);

            return BlockedResponse(defense);
        }

        var user = await userManager.FindByNameAsync(request.Username);

        LoginOutcome outcome;
        if (user is null)
        {
            passwordHasher.VerifyHashedPassword(new IdentityUser(), DummyHash, request.Password);
            outcome = LoginOutcome.UnknownUser;
        }
        else
        {
            //lockoutOnFailure: false --> lockout belongs to the defense pipeline
            var result = await signInManager.CheckPasswordSignInAsync(
                user, request.Password, lockoutOnFailure: false);
            outcome = result.Succeeded ? LoginOutcome.Success : LoginOutcome.WrongPassword;
        }

        await RecordOutcomeAsync(context, outcome);

        logger.Log(
            outcome == LoginOutcome.Success ? LogLevel.Information : LogLevel.Warning,
            "Login attempt for {Username} from {SourceIp} finished with outcome {Outcome}.",
            request.Username, sourceIp, outcome);

        return outcome == LoginOutcome.Success
            ? Ok(new { Message = "Login successful." })
            : Unauthorized(new { Message = InvalidCredentialsMessage });
    }

    private async Task RecordOutcomeAsync(DefenseContext context, LoginOutcome outcome)
    {
        // CancellationToken.None on purpose: if we passed RequestAborted, an attacker could drop
        // the connection right after sending a guess and the failure would never be counted.
        foreach (var sink in outcomeSinks)
        {
            if (outcome == LoginOutcome.Success)
            {
                await sink.RecordSuccessAsync(context, CancellationToken.None);
            }
            else
            {
                // Unknown users count as failures too, otherwise lockout would reveal which usernames exist.
                await sink.RecordFailureAsync(context, CancellationToken.None);
            }
        }
    }

    private IActionResult BlockedResponse(DefenseResult defense)
    {
        if (defense.RetryAfter is { } retryAfter)
        {
            var seconds = (int)Math.Ceiling(retryAfter.TotalSeconds);
            Response.Headers["Retry-After"] = seconds.ToString(CultureInfo.InvariantCulture);
        }

        // 423 Locked for lockout, 429 stays for rate limiting and everything else.
        var statusCode = defense.BlockedBy == LockoutHandler.Name
            ? StatusCodes.Status423Locked
            : StatusCodes.Status429TooManyRequests;

        return StatusCode(statusCode, new { Message = BlockedMessage });
    }
}