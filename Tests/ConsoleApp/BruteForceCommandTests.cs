using System.Net;
using ConsoleApp;

namespace Tests.ConsoleApp;

public sealed class BruteForceCommandTests
{
    private static readonly Uri Target = new("http://127.0.0.1:5104/api/auth/login");

    [Fact]
    public async Task RunAsync_Found_PrintsSummaryAndReturnsOk()
    {
        using var passwords = TempFile.With("a\nb\nc\n");
        var (exit, stdout, stderr, _) = await RunAsync(passwords.Path,
            HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized, HttpStatusCode.OK);

        Assert.Equal(BruteForceCommand.ExitOk, exit);
        Assert.Contains("Found", stdout);
        Assert.Contains("Attempts: 3", stdout);
        Assert.Equal("", stderr);
    }

    [Fact]
    public async Task RunAsync_Blocked_PrintsBlockedAndReturnsOk()
    {
        using var passwords = TempFile.With("a\nb\nc\n");
        var (exit, stdout, _, _) = await RunAsync(passwords.Path,
            HttpStatusCode.Unauthorized, HttpStatusCode.Locked);

        Assert.Equal(BruteForceCommand.ExitOk, exit);
        Assert.Contains("Blocked", stdout);
        Assert.Contains("Attempts: 2", stdout);
    }

    [Fact]
    public async Task RunAsync_Exhausted_PrintsExhaustedAndReturnsOk()
    {
        using var passwords = TempFile.With("a\nb\n");
        var (exit, stdout, _, _) = await RunAsync(passwords.Path,
            HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized);

        Assert.Equal(BruteForceCommand.ExitOk, exit);
        Assert.Contains("Exhausted", stdout);
    }

    [Fact]
    public async Task RunAsync_PublicTarget_ReturnsErrorWithoutSendingRequests()
    {
        using var passwords = TempFile.With("a\n");
        var handler = StubHttpMessageHandler.FromSequence();
        var command = NewCommand(handler, out _, out var stderr);

        var exit = await command.RunAsync(
            new BruteForceCommandArgs(new Uri("http://8.8.8.8/api/auth/login"), "weak", passwords.Path,
                DelayBetweenAttempts: TimeSpan.Zero));

        Assert.Equal(BruteForceCommand.ExitError, exit);
        Assert.Contains("allowed", stderr.ToString());
        Assert.Empty(handler.Bodies);
    }

    [Fact]
    public async Task RunAsync_UnexpectedStatus_ReturnsError()
    {
        using var passwords = TempFile.With("a\n");
        var (exit, _, stderr, _) = await RunAsync(passwords.Path, HttpStatusCode.InternalServerError);

        Assert.Equal(BruteForceCommand.ExitError, exit);
        Assert.Contains("500", stderr);
    }

    [Fact]
    public async Task RunAsync_MissingPasswordFile_ReturnsError()
    {
        var missing = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.txt");
        var (exit, _, stderr, handler) = await RunAsync(missing);

        Assert.Equal(BruteForceCommand.ExitError, exit);
        Assert.Contains("password file", stderr);
        Assert.Empty(handler.Bodies);
    }

    [Fact]
    public async Task RunAsync_EmptyPasswordFile_ReturnsError()
    {
        using var passwords = TempFile.With("\n  \n");
        var (exit, _, stderr, handler) = await RunAsync(passwords.Path);

        Assert.Equal(BruteForceCommand.ExitError, exit);
        Assert.Contains("no usable passwords", stderr);
        Assert.Empty(handler.Bodies);
    }

    [Fact]
    public async Task RunAsync_NonPositiveMaxAttempts_ReturnsError()
    {
        using var passwords = TempFile.With("a\n");
        var command = NewCommand(StubHttpMessageHandler.FromSequence(), out _, out var stderr);

        var exit = await command.RunAsync(
            new BruteForceCommandArgs(Target, "weak", passwords.Path, MaxAttempts: 0));

        Assert.Equal(BruteForceCommand.ExitError, exit);
        Assert.Contains("invalid arguments", stderr.ToString());
    }

    [Fact]
    public async Task RunAsync_MaxAttempts_LimitsRequests()
    {
        using var passwords = TempFile.With("a\nb\nc\nd\n");
        var handler = StubHttpMessageHandler.FromSequence(
            HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized,
            HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized);
        var command = NewCommand(handler, out var stdout, out _);

        var exit = await command.RunAsync(
            new BruteForceCommandArgs(Target, "weak", passwords.Path,
                MaxAttempts: 2, DelayBetweenAttempts: TimeSpan.Zero));

        Assert.Equal(BruteForceCommand.ExitOk, exit);
        Assert.Equal(2, handler.Bodies.Count);
        Assert.Contains("Attempts: 2", stdout.ToString());
    }

    [Fact]
    public async Task RunAsync_Cancelled_ReturnsCancelledExitCode()
    {
        using var passwords = TempFile.With("a\nb\n");
        var handler = StubHttpMessageHandler.FromSequence(
            HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized);
        var command = NewCommand(handler, out _, out var stderr);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var exit = await command.RunAsync(
            new BruteForceCommandArgs(Target, "weak", passwords.Path, DelayBetweenAttempts: TimeSpan.Zero),
            cts.Token);

        Assert.Equal(BruteForceCommand.ExitCancelled, exit);
        Assert.Contains("Cancelled", stderr.ToString());
        Assert.Empty(handler.Bodies);
    }

    private static async Task<(int Exit, string Stdout, string Stderr, StubHttpMessageHandler Handler)> RunAsync(
        string passwordFile, params HttpStatusCode[] responses)
    {
        var handler = StubHttpMessageHandler.FromSequence(responses);
        var command = NewCommand(handler, out var stdout, out var stderr);

        var exit = await command.RunAsync(
            new BruteForceCommandArgs(Target, "weak", passwordFile, DelayBetweenAttempts: TimeSpan.Zero));

        return (exit, stdout.ToString(), stderr.ToString(), handler);
    }

    private static BruteForceCommand NewCommand(
        StubHttpMessageHandler handler, out StringWriter stdout, out StringWriter stderr)
    {
        stdout = new StringWriter();
        stderr = new StringWriter();
        return new BruteForceCommand(new HttpClient(handler), stdout, stderr);
    }

    private sealed class TempFile : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"{Guid.NewGuid()}.txt");

        public static TempFile With(string content)
        {
            var file = new TempFile();
            File.WriteAllText(file.Path, content);
            return file;
        }

        public void Dispose() => File.Delete(Path);
    }
}