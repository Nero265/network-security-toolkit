using System.CommandLine;
using System.Net;
using ConsoleApp;

namespace Tests.ConsoleApp;

public sealed class CliTests
{
    private const string Url = "http://127.0.0.1:5104/api/auth/login";

    [Fact]
    public async Task BruteForce_ValidArguments_RunsSimulationAndReturnsOk()
    {
        using var passwords = TempFile.With("a\nb\n");
        var handler = StubHttpMessageHandler.FromSequence(HttpStatusCode.Unauthorized, HttpStatusCode.OK);

        var (exit, stdout, _) = await RunAsync(handler,
            "brute-force", "--url", Url, "--username", "weak", "--passwords", passwords.Path, "--delay-ms", "0");

        Assert.Equal(BruteForceCommand.ExitOk, exit);
        Assert.Contains("Found", stdout);
        Assert.Equal(2, handler.Bodies.Count);
    }

    [Fact]
    public async Task BruteForce_WithoutMaxAttempts_UsesCoreDefaultOf100()
    {
        var lines = string.Join('\n', Enumerable.Range(0, 150).Select(i => $"pw{i}"));
        using var passwords = TempFile.With(lines);
        var handler = new StubHttpMessageHandler(_ => HttpStatusCode.Unauthorized);

        var (exit, stdout, _) = await RunAsync(handler,
            "brute-force", "--url", Url, "--username", "weak", "--passwords", passwords.Path, "--delay-ms", "0");

        Assert.Equal(BruteForceCommand.ExitOk, exit);
        Assert.Equal(100, handler.Bodies.Count);
        Assert.Contains("Exhausted", stdout);
    }

    [Fact]
    public async Task BruteForce_ExplicitMaxAttempts_OverridesDefault()
    {
        using var passwords = TempFile.With("a\nb\nc\nd\n");
        var handler = new StubHttpMessageHandler(_ => HttpStatusCode.Unauthorized);

        var (exit, _, _) = await RunAsync(handler,
            "brute-force", "--url", Url, "--username", "weak", "--passwords", passwords.Path,
            "--max-attempts", "3", "--delay-ms", "0");

        Assert.Equal(BruteForceCommand.ExitOk, exit);
        Assert.Equal(3, handler.Bodies.Count);
    }

    [Fact]
    public async Task BruteForce_MissingRequiredOption_FailsWithoutSendingRequests()
    {
        var handler = StubHttpMessageHandler.FromSequence();

        var (exit, _, stderr) = await RunAsync(handler,
            "brute-force", "--url", Url, "--username", "weak");

        Assert.NotEqual(0, exit);
        Assert.NotEqual("", stderr);
        Assert.Empty(handler.Bodies);
    }

    [Fact]
    public async Task BruteForce_NonNumericMaxAttempts_FailsWithoutSendingRequests()
    {
        using var passwords = TempFile.With("a\n");
        var handler = StubHttpMessageHandler.FromSequence();

        var (exit, _, stderr) = await RunAsync(handler,
            "brute-force", "--url", Url, "--username", "weak", "--passwords", passwords.Path,
            "--max-attempts", "many");

        Assert.NotEqual(0, exit);
        Assert.NotEqual("", stderr);
        Assert.Empty(handler.Bodies);
    }

    [Theory]
    [InlineData("/api/auth/login")]
    [InlineData("ftp://127.0.0.1/login")]
    [InlineData("file:///etc/passwd")]
    public async Task BruteForce_NonHttpUrl_ReturnsErrorWithoutSendingRequests(string badUrl)
    {
        using var passwords = TempFile.With("a\n");
        var handler = StubHttpMessageHandler.FromSequence();

        var (exit, _, stderr) = await RunAsync(handler,
            "brute-force", "--url", badUrl, "--username", "weak", "--passwords", passwords.Path);

        Assert.Equal(BruteForceCommand.ExitError, exit);
        Assert.Contains("--url", stderr);
        Assert.Empty(handler.Bodies);
    }

    private static async Task<(int Exit, string Stdout, string Stderr)> RunAsync(
        StubHttpMessageHandler handler, params string[] args)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        using var client = new HttpClient(handler);

        var exit = await Cli.Build(client, stdout, stderr)
            .Parse(args)
            .InvokeAsync(new InvocationConfiguration { Output = stdout, Error = stderr });

        return (exit, stdout.ToString(), stderr.ToString());
    }
}