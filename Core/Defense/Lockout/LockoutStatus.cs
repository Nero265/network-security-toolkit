namespace Core.Defense.Lockout;

public readonly record struct LockoutStatus(
    bool IsLocked,
    int FailedAttempts,
    TimeSpan? RetryAfter,
    bool JustLocked = false)
{
    public static LockoutStatus None => default;
}