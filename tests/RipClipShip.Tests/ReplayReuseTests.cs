using System.IO;
using RipClipShip.Capture;
using Xunit;

namespace RipClipShip.Tests;

public class ReplayReuseTests
{
    private static void Add(ReplayBuffer ring, double time, byte[] data, bool key = true)
    {
        ring.BeginVideo(time, key);
        ring.Write(data);
        ring.CompleteVideo();
    }

    private static byte[] Read(ClipSnapshot clip)
    {
        using var stream = new MemoryStream();
        clip.WriteTo(stream);
        return stream.ToArray();
    }

    [Fact]
    public void KeyframePaddingStaysBelow16KiBPerGroup()
    {
        var ring = new ReplayBuffer(300, 16 << 20);
        var data = new byte[65537];
        for (int i = 0; i < 120; i++) Add(ring, i, data);
        Assert.Equal(120L * data.Length, ring.Memory.Payload);
        Assert.InRange(ring.Memory.Pages - ring.Memory.Payload, 0L, 120L * 16384 - 1);
        Assert.Equal(ring.Memory.Payload, ring.Snapshot(120).Length);
    }

    [Fact]
    public void ExpiredPagesAreReusedWithoutExposingStaleBytes()
    {
        var ring = new ReplayBuffer(1, 1 << 20);
        Add(ring, 0, new byte[ReplayBuffer.PageSize + 1]);
        Add(ring, 2, [1]);
        Assert.Equal(2, ring.SparePages);
        Add(ring, 2.5, [2, 3]);
        Assert.Equal(1, ring.SparePages);
        Assert.Equal(new byte[] { 1, 2, 3 }, Read(ring.Snapshot(3)));
    }

    [Fact]
    public void PartialAndFullSnapshotsSurviveRepeatedEviction()
    {
        var ring = new ReplayBuffer(1, 1 << 20);
        var data = Enumerable.Repeat((byte)42, 70000).ToArray();
        Add(ring, 0, data);
        Add(ring, .5, [77], false);
        var partial = ring.Snapshot(.1);
        var full = ring.Snapshot(1);
        Add(ring, 2, [8]);
        Assert.Equal(0, ring.SparePages);
        for (int i = 4; i <= 40; i += 2) Add(ring, i, new byte[72000]);
        Assert.Equal(data, Read(partial));
        Assert.Equal(data.Append((byte)77).ToArray(), Read(full));
    }

    [Fact]
    public void ByteLimitEvictionBoundsThePoolAndPreservesSavedPages()
    {
        var ring = new ReplayBuffer(300, ReplayBuffer.PageSize);
        Add(ring, 0, [5]);
        var clip = ring.Snapshot(1);
        Add(ring, 1, new byte[ReplayBuffer.PageSize]);
        Assert.Equal(0, ring.SparePages);
        Add(ring, 2, new byte[2 * ReplayBuffer.PageSize]);
        Assert.Equal(1, ring.SparePages);
        Add(ring, 3, [9]);
        Assert.Equal(new byte[] { 9 }, Read(ring.Snapshot(4)));
        Assert.Equal(new byte[] { 5 }, Read(clip));
    }
}
