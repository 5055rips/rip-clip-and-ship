using System.IO;
using RipClipShip.Capture;
using Xunit;

namespace RipClipShip.Tests;

public class LivePipeTests
{
    [Fact]
    public void LiveFramesShareOneInitialSyncPoint()
    {
        var mux = new NutMux(64, 64, 60);
        using var output = new MemoryStream();
        mux.WriteHeader(output);
        var picture = new byte[64 * 64 * 3 / 2];
        for (int i = 0; i < 120; i++)
            mux.WriteFrame(output, picture, i * 1_000_000L / 60);
        ReadOnlySpan<byte> sync = [0x4e, 0x4b, 0xe4, 0xad, 0xee, 0xca, 0x45, 0x69];
        ReadOnlySpan<byte> stream = output.ToArray();
        var first = stream.IndexOf(sync);
        Assert.True(first > 0);
        Assert.Equal(first, stream.LastIndexOf(sync));
    }
}
