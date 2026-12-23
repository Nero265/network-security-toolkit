using System.Globalization;
using Core.BruteForce;

namespace ConsoleApp;

public sealed class BruteForceCommand(HttpClient httpClient, TextWriter output, TextWriter error)
{
    public const int ExitOk = 0;
    public const int ExitError = 1;
    public const int ExitCancelled = 130;

    public async Task<int> RunAsync(BruteForceCommandArgs args, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(args);

        var options = new BruteForceOptions
        {
            TargetUrl = args.TargetUrl,
            Username = args.Username,
            Passwords = []
        };

        if (args.MaxAttempts is { } maxAttempts)
            options = options with { MaxAttempts = maxAttempts };
        if (args.DelayBetweenAttempts is { } delay)
            options = options with { DelayBetweenAttempts = delay };

        IReadOnlyList<string> passwords;
        try
        {
            passwords = PasswordFileReader.Read(args.PasswordFile, options.MaxAttempts);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await error.WriteLineAsync($"Error: could not read password file '{args.PasswordFile}': {ex.Message}");
            return ExitError;
        }
        catch (ArgumentException ex)
        {
            await error.WriteLineAsync($"Error: invalid arguments: {ex.Message}");
            return ExitError;
        }

        if (passwords.Count == 0)
        {
            await error.WriteLineAsync($"Error: password file '{args.PasswordFile}' contains no usable passwords.");
            return ExitError;
        }

        options = options with { Passwords = passwords };

        try
        {
            var simulator = new BruteForceSimulator(httpClient);
            var result = await simulator.RunAsync(options, cancellationToken);
            
            await output.WriteLineAsync($"Outcome:  {result.Outcome}");
            await output.WriteLineAsync($"Attempts: {result.Attempts}");
            await output.WriteLineAsync(
                $"Elapsed:  {result.Elapsed.TotalSeconds.ToString("F2", CultureInfo.InvariantCulture)} s");
            return ExitOk;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await error.WriteLineAsync("Cancelled.");
            return ExitCancelled;
        }
        catch (Exception ex) when (ex is InvalidOperationException
                                       or HttpRequestException
                                       or TimeoutException
                                       or ArgumentException)
        {
            await error.WriteLineAsync($"Error: {ex.Message}");
            return ExitError;
        }
    }
}