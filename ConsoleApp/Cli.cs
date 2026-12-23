using System.CommandLine;

namespace ConsoleApp;

public static class Cli
{
    public static RootCommand Build(HttpClient httpClient, TextWriter output, TextWriter error)
    {
        var url = new Option<string>("--url")
        {
            Description = "Login endpoint of the project's own app (loopback/private addresses only).",
            Required = true
        };
        var username = new Option<string>("--username")
        {
            Description = "Account to attack.",
            Required = true
        };
        var passwords = new Option<string>("--passwords")
        {
            Description = "Path to a text file with one password per line (blank lines ignored).",
            Required = true
        };
        var maxAttempts = new Option<int>("--max-attempts")
        {
            Description = "Maximum number of login attempts (default: 100)."
        };
        var delayMs = new Option<int>("--delay-ms")
        {
            Description = "Delay between attempts in milliseconds (default: 100)."
        };

        var bruteForce = new Command("brute-force", "Run the brute-force simulation against the project's own login endpoint.")
        {
            url, username, passwords, maxAttempts, delayMs
        };

        bruteForce.SetAction(async (parseResult, cancellationToken) =>
        {
            if (!Uri.TryCreate(parseResult.GetValue(url), UriKind.Absolute, out var targetUrl)
                || targetUrl.Scheme is not ("http" or "https"))
            {
                await error.WriteLineAsync("Error: --url must be an absolute http(s) URL.");
                return BruteForceCommand.ExitError;
            }

            // GetResult is null when the option was not given, so Core's defaults stay the only ones.
            var args = new BruteForceCommandArgs(
                targetUrl,
                parseResult.GetValue(username)!,
                parseResult.GetValue(passwords)!,
                parseResult.GetResult(maxAttempts) is null ? null : parseResult.GetValue(maxAttempts),
                parseResult.GetResult(delayMs) is null
                    ? null
                    : TimeSpan.FromMilliseconds(parseResult.GetValue(delayMs)));

            return await new BruteForceCommand(httpClient, output, error).RunAsync(args, cancellationToken);
        });

        return new RootCommand("Network Security Toolkit CLI") { bruteForce };
    }
}