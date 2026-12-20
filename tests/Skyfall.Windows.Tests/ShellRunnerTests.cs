using Skyfall.Windows.Actions;

namespace Skyfall.Windows.Tests;

/// <summary>The real PowerShell runner behind Drive mode's run command (local, harmless commands only).</summary>
public sealed class ShellRunnerTests
{
    [Fact]
    public async Task Output_and_exit_code_come_back()
    {
        var ok = await ShellRunner.RunAsync("Write-Output 'hello from skyfall'; 'two \"quoted\" words'", default);
        Assert.True(ok.Ok, ok.Message);
        Assert.Contains("hello from skyfall", ok.Message);
        Assert.Contains("two \"quoted\" words", ok.Message);

        var bad = await ShellRunner.RunAsync("Write-Error 'nope'; exit 3", default);
        Assert.False(bad.Ok);
        Assert.StartsWith("exit 3", bad.Message);
        Assert.Contains("nope", bad.Message);
    }

    [Fact]
    public async Task A_command_that_runs_too_long_is_stopped()
    {
        var r = await ShellRunner.RunAsync("Start-Sleep -Seconds 30", default, TimeSpan.FromSeconds(1));
        Assert.False(r.Ok);
        Assert.Contains("stopped", r.Message);
    }

    [Fact]
    public async Task Stopping_the_task_kills_the_command()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ShellRunner.RunAsync("Start-Sleep -Seconds 30", cts.Token));
    }
}
