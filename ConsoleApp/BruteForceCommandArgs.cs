namespace ConsoleApp;

public record BruteForceCommandArgs(
    Uri TargetUrl,
    string Username,
    string PasswordFile,
    int? MaxAttempts = null,
    TimeSpan? DelayBetweenAttempts = null);