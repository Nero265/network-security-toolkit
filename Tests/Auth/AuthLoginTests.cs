using System.Net;
using System.Net.Http.Json;

namespace Tests.Auth;

public sealed class AuthLoginTests : IAsyncLifetime
{
    private const string UserName = "testuser";
    private const string Password = "Str0ng!Passw0rd";

    private readonly AuthApiFactory _factory = new();
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        await _factory.SeedUserAsync(UserName, Password);
        _client = _factory.CreateClient();
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    private Task<HttpResponseMessage> LoginAsync(string username, string password) =>
        _client.PostAsJsonAsync("/api/auth/login", new { username, password });

    [Fact]
    public async Task Login_WithValidCredentials_ReturnsOk()
    {
        var response = await LoginAsync(UserName, Password);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Login_WithWrongPassword_ReturnsUnauthorized()
    {
        var response = await LoginAsync(UserName, "wrong-password");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Login_WithUnknownUser_ReturnsUnauthorized()
    {
        var response = await LoginAsync("nobody", Password);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Login_UnknownUserAndWrongPassword_ReturnIdenticalResponses()
    {
        var wrongPassword = await LoginAsync(UserName, "wrong-password");
        var unknownUser = await LoginAsync("nobody", "wrong-password");

        Assert.Equal(wrongPassword.StatusCode, unknownUser.StatusCode);
        Assert.Equal(
            await wrongPassword.Content.ReadAsStringAsync(),
            await unknownUser.Content.ReadAsStringAsync());
    }
    private async Task FailAsync(string username, int times)
    {
        for (var i = 0; i < times; i++)
        {
            var response = await LoginAsync(username, "wrong-password");
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
    }
    
    [Fact]
    public async Task Login_AfterMaxFailures_ReturnsLockedWithRetryAfter()
    {
        await FailAsync(UserName, AuthApiFactory.MaxFailedAttempts);
    
        var blocked = await LoginAsync(UserName, "wrong-password");
    
        Assert.Equal(HttpStatusCode.Locked, blocked.StatusCode);
        var retryAfter = blocked.Headers.RetryAfter?.Delta;
        Assert.NotNull(retryAfter);
        Assert.InRange(retryAfter.Value.TotalSeconds, 1d, AuthApiFactory.LockoutDuration.TotalSeconds);
    }
    
    [Fact]
    public async Task Login_OneFailureBelowLimit_IsNotLocked()
    {
        await FailAsync(UserName, AuthApiFactory.MaxFailedAttempts - 1);
    
        var response = await LoginAsync(UserName, Password);
    
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
    
    [Fact]
    public async Task Login_WhenLocked_CorrectPasswordIsAlsoBlocked()
    {
        await FailAsync(UserName, AuthApiFactory.MaxFailedAttempts);
    
        var response = await LoginAsync(UserName, Password);
    
        Assert.Equal(HttpStatusCode.Locked, response.StatusCode);
    }
    
    [Fact]
    public async Task Login_SuccessfulLogin_ResetsFailureCounter()
    {
        await FailAsync(UserName, AuthApiFactory.MaxFailedAttempts - 1);
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(UserName, Password)).StatusCode);
    
        await FailAsync(UserName, AuthApiFactory.MaxFailedAttempts - 1); // would lock if the counter was not reset
    
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(UserName, Password)).StatusCode);
    }
    
    [Fact]
    public async Task Login_LockoutDoesNotAffectOtherUsers()
    {
        await FailAsync(UserName, AuthApiFactory.MaxFailedAttempts);
    
        var other = await LoginAsync("nobody", "wrong-password");
    
        Assert.Equal(HttpStatusCode.Unauthorized, other.StatusCode);
    }
    
    [Fact]
    public async Task Login_LockedUnknownUserAndLockedRealUser_ReturnIdenticalResponses()
    {
        await FailAsync(UserName, AuthApiFactory.MaxFailedAttempts);
        await FailAsync("nobody", AuthApiFactory.MaxFailedAttempts);
    
        var real = await LoginAsync(UserName, "wrong-password");
        var unknown = await LoginAsync("nobody", "wrong-password");
    
        Assert.Equal(HttpStatusCode.Locked, real.StatusCode);
        Assert.Equal(real.StatusCode, unknown.StatusCode);
        Assert.Equal(
            await real.Content.ReadAsStringAsync(),
            await unknown.Content.ReadAsStringAsync());
    }
}