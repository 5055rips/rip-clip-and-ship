using Xunit;

namespace RipClipShip.Tests;

public class ClipSaveStateTests
{
    [Fact]
    public void ReopeningUsesTheOriginalDeadlineAndDoesNotRequestAnotherReveal()
    {
        var save = new ClipSaveState();
        Assert.True(save.TryBegin(true, 100, 5, editorOpen: false));
        Assert.True(save.NeedsEditor);
        Assert.Equal(5, save.RemainingSeconds(100));
        Assert.Equal(5, save.RemainingSeconds(1099));
        save.EditorOpened();
        Assert.Equal(4, save.RemainingSeconds(1100));
        save.EditorOpened();
        Assert.Equal(1, save.RemainingSeconds(5099));
        Assert.Equal(0, save.RemainingSeconds(5100));
        Assert.Equal(0, save.RemainingSeconds(7000));
        Assert.True(save.Active);
        Assert.False(save.NeedsEditor);
        save.Finish("new.mp4", 10);
        Assert.False(save.Active);
        Assert.Empty(save.Deferred);
    }

    [Theory]
    [InlineData(false, 15, 0)]
    [InlineData(true, 0, 0)]
    [InlineData(true, -10, 0)]
    [InlineData(true, 30, 15)]
    public void ManualSavesSkipPostRollAndDeathDelayIsBounded(bool death, int postRoll, int expected)
    {
        var save = new ClipSaveState();
        Assert.True(save.TryBegin(death, 2000, postRoll, editorOpen: true));
        Assert.Equal(expected, save.RemainingSeconds(2000));
        Assert.True(save.Active);
        Assert.False(save.NeedsEditor);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ASecondRequestCannotReplaceOrClearAnActiveSave(bool death)
    {
        var save = new ClipSaveState();
        Assert.True(save.TryBegin(death, 0, 4, editorOpen: false));
        Assert.False(save.TryBegin(!death, 500, 9, editorOpen: true));
        Assert.Equal(death, save.IsDeath);
        Assert.Equal(death ? 3 : 0, save.RemainingSeconds(1000));
        Assert.True(save.NeedsEditor);
        Assert.False(save.TryBegin(false, 5000, 0, editorOpen: true));
        save.Finish();
        Assert.False(save.Active);
        Assert.False(save.IsDeath);
        Assert.False(save.NeedsEditor);
        Assert.True(save.TryBegin(!death, 6000, 3, editorOpen: true));
    }

    [Fact]
    public void CancellationPreservesEarlierSuccessfulClipsUntilTheLibraryOpens()
    {
        var save = new ClipSaveState();
        save.TryBegin(false, 0, 0, editorOpen: false);
        save.Finish("first.mp4", 12);
        save.TryBegin(true, 500, 4, editorOpen: false);
        save.Finish();
        Assert.Equal(0, save.RemainingSeconds(600));
        Assert.False(save.Active);
        Assert.True(save.NeedsEditor);
        Assert.Equal(("first.mp4", 12d), Assert.Single(save.Deferred));
        save.EditorOpened();
        Assert.Empty(save.Deferred);
        Assert.False(save.NeedsEditor);
    }
}
