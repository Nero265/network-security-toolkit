using Microsoft.Extensions.Logging;

namespace Core.Defense.Lockout;

public sealed class LockoutOutcomeSink(ILockoutStore store, ILogger<LockoutOutcomeSink> logger) : IDefenseOutcomeSink
{
    public async ValueTask RecordFailureAsync(DefenseContext context, CancellationToken cancellationToken = default)
    {
        var key = LockoutKey.Create(context.Username, context.IpAddress);
        var status = await store.RegisterFailureAsync(key, cancellationToken);

        if (status.JustLocked)
        {
            // Logs the normalized key (bounded length), not the raw attacker-controlled input.
            logger.LogWarning(
                "Lockout started for {Username} from {SourceIp} after {FailedAttempts} failed attempts; locked for {LockoutDuration}.",
                key.Username, key.Ip, status.FailedAttempts, status.RetryAfter);
        }
    }

    public async ValueTask RecordSuccessAsync(DefenseContext context, CancellationToken cancellationToken = default)
    {
        await store.ResetAsync(
            LockoutKey.Create(context.Username, context.IpAddress), cancellationToken);
    }
}