using Skyfall.Core.Agent;

namespace Skyfall.Core.Tests;

public class TargetLockTests
{
    private const nint Browser = 100;

    [Fact]
    public void A_request_stays_pinned_to_the_app_it_started_in_until_it_ends()
    {
        var target = new TargetLock();
        target.Begin(Browser, locked: true);
        Assert.Equal(Browser, target.Locked);
        target.End();
        Assert.Null(target.Locked);
        Assert.Equal(Browser, target.Last);
    }

    [Fact]
    public void Drive_is_not_pinned()
    {
        var target = new TargetLock();
        target.Begin(Browser, locked: false);
        Assert.Null(target.Locked);
    }

    [Fact]
    public void Starting_with_no_app_is_not_pinned()
    {
        var target = new TargetLock();
        target.Begin(0, locked: true);
        Assert.Null(target.Locked);
    }
}
