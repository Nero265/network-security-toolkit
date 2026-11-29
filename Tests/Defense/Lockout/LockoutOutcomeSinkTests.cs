using System.Net;
using Core.Defense;
using Core.Defense.Lockout;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace Tests.Defense.Lockout;

public sealed class LockoutOutcomeSinkTests
{
    private const int MaxAttempts = 3;

    private readonly CapturingLogger<LockoutOutcomeSink> _logger = new();
    private readonly LockoutOutcomeSink _sink;

    public LockoutOutcomeSinkTests()
    {
        var store = new InMemoryLockoutStore(
            new LockoutOptions { MaxFailedAttempts = MaxAttempts, LockoutDuration = TimeSpan.FromMinutes(15) },
            new FakeTimeProvider());

        _sink = new LockoutOutcomeSink(store, _logger);
    }

    private static DefenseContext Ctx() => new("alice", IPAddress.Parse("10.0.0.5"));

    private async Task Fail(int times)
    {
        for (var i = 0; i < times; i++)
        {
            await _sink.RecordFailureAsync(Ctx());
        }
    }

    [Fact]
    public async Task FailuresBelowLimit_AreNotLogged()
    {
        await Fail(MaxAttempts - 1);

        Assert.Empty(_logger.Entries);
    }

    [Fact]
    public async Task ReachingLimit_LogsOneWarning_WithNormalizedKey()
    {
        await Fail(MaxAttempts);

        var entry = Assert.Single(_logger.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Contains("ALICE", entry.Message);
        Assert.Contains("10.0.0.5", entry.Message);
    }

    [Fact]
    public async Task FailuresWhileAlreadyLocked_DoNotLogAgain()
    {
        await Fail(MaxAttempts + 2);

        Assert.Single(_logger.Entries);
    }

    [Fact]
    public async Task Success_IsNotLogged()
    {
        await _sink.RecordSuccessAsync(Ctx());

        Assert.Empty(_logger.Entries);
    }
}