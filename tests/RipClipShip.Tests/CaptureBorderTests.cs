using RipClipShip.Capture;
using Xunit;

namespace RipClipShip.Tests;

public class CaptureBorderTests
{
    [Fact]
    public async Task ExistingPermissionAppliesBeforeCaptureStartsOnEverySession()
    {
        var permission = Task.FromResult(true);
        var changes = 0;
        for (var i = 1; i <= 2; i++)
        {
            var result = CaptureBorder.TryHideAsync(permission, () => changes++);
            Assert.Equal(i, changes);
            await result;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PendingConsentDoesNotBlockAndOnlyApprovalHidesTheBorder(bool allowed)
    {
        var permission = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var hidden = false;
        var result = CaptureBorder.TryHideAsync(permission.Task, () => hidden = true);
        Assert.False(hidden);
        permission.SetResult(allowed);
        await result;
        Assert.Equal(allowed, hidden);
    }

    [Fact]
    public async Task WindowsErrorsDoNotPreventRecording()
    {
        var hidden = false;
        await CaptureBorder.TryHideAsync(Task.FromException<bool>(new UnauthorizedAccessException()), () => hidden = true);
        Assert.False(hidden);
        await CaptureBorder.TryHideAsync(Task.FromResult(true), () => throw new ObjectDisposedException("session"));
    }
}
