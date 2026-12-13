using Gropik.Core;
using Xunit;

public class FrameTests
{
    static byte[] Jpeg(int n) => Enumerable.Range(0, n).Select(i => (byte)(i % 251 + 1)).ToArray();

    [Fact] public void Packet_roundtrip()
    {
        var tiles = new[] { new FrameTile(0, 0, 100, 50, Jpeg(40)), new FrameTile(100, 50, 28, 14, Jpeg(7)) };
        var bytes = FramePacket.Write(new FrameHeader(77, 128, 64, FramePacket.FlagRefine, 3, 61), tiles);
        Assert.True(FramePacket.TryRead(bytes, out var h, out var refs));
        Assert.Equal(77u, h.Seq); Assert.Equal(128, h.Width); Assert.Equal(64, h.Height); Assert.Equal(FramePacket.FlagRefine, h.Flags); Assert.Equal(3, h.Level); Assert.Equal(61, h.RttMs);
        Assert.Equal(2, refs.Count);
        Assert.Equal(tiles[1].Jpeg, bytes.AsSpan(refs[1].Offset, refs[1].Length).ToArray());
    }

    [Fact] public void Frame_with_no_tiles_is_valid() =>
        Assert.True(FramePacket.TryRead(FramePacket.Write(new FrameHeader(1, 10, 10, 0, 0, 0), Array.Empty<FrameTile>()), out _, out var t) && t.Count == 0);

    [Fact] public void Malformed_packets_are_rejected()
    {
        var good = FramePacket.Write(new FrameHeader(1, 128, 64, 0, 0, 0), new[] { new FrameTile(0, 0, 128, 64, Jpeg(30)) });
        Assert.True(FramePacket.TryRead(good, out _, out _));
        Assert.False(FramePacket.TryRead(good[..^1], out _, out _));                                         // truncated
        Assert.False(FramePacket.TryRead(good.Concat(new byte[] { 0 }).ToArray(), out _, out _));            // trailing byte
        var badMagic = (byte[])good.Clone(); badMagic[0] = 0; Assert.False(FramePacket.TryRead(badMagic, out _, out _));
        var badVer = (byte[])good.Clone(); badVer[1] = 9; Assert.False(FramePacket.TryRead(badVer, out _, out _));
        Assert.False(FramePacket.TryRead(new byte[5], out _, out _));
        Assert.False(FramePacket.TryRead(Array.Empty<byte>(), out _, out _));
    }

    [Fact] public void Tiles_outside_the_frame_or_with_huge_lengths_are_rejected()
    {
        Assert.False(FramePacket.TryRead(FramePacket.Write(new FrameHeader(1, 100, 100, 0, 0, 0), new[] { new FrameTile(90, 0, 20, 10, Jpeg(5)) }), out _, out _));   // sticks out right
        Assert.False(FramePacket.TryRead(FramePacket.Write(new FrameHeader(1, 100, 100, 0, 0, 0), new[] { new FrameTile(0, 0, 0, 10, Jpeg(5)) }), out _, out _));      // zero width
        var good = FramePacket.Write(new FrameHeader(1, 100, 100, 0, 0, 0), new[] { new FrameTile(0, 0, 10, 10, Jpeg(5)) });
        var lie = (byte[])good.Clone(); lie[16 + 8] = 0xFF; lie[16 + 9] = 0xFF; lie[16 + 10] = 0xFF; lie[16 + 11] = 0x7F;                                              // claims 2 GB
        Assert.False(FramePacket.TryRead(lie, out _, out _));
        var zeroSize = (byte[])good.Clone(); zeroSize[6] = 0; zeroSize[7] = 0; Assert.False(FramePacket.TryRead(zeroSize, out _, out _));
    }

    // ---- quality controller
    static readonly DateTime T0 = new(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc);

    [Fact] public void Slow_acks_step_the_quality_down_with_a_cooldown()
    {
        var q = new QualityController(); Assert.Equal(2, q.Level);
        q.OnAck(400, T0.AddSeconds(5));  Assert.Equal(1, q.Level);
        q.OnAck(400, T0.AddSeconds(5.2)); Assert.Equal(1, q.Level);                // too soon after the last change
        q.OnAck(400, T0.AddSeconds(6.5)); Assert.Equal(0, q.Level);
        q.OnAck(400, T0.AddSeconds(9));  Assert.Equal(0, q.Level);                 // cannot go below the lowest
    }

    [Fact] public void Fast_acks_step_up_slowly_and_stop_at_the_top()
    {
        var q = new QualityController();
        var t = T0.AddSeconds(10);
        for (var i = 0; i < 20; i++) { q.OnAck(20, t); t = t.AddSeconds(3.1); }
        Assert.Equal(QualityController.Ladder.Length - 1, q.Level);
    }

    [Fact] public void A_middling_delay_changes_nothing()
    {
        var q = new QualityController();
        for (var i = 0; i < 30; i++) q.OnAck(120, T0.AddSeconds(10 + i * 4));
        Assert.Equal(2, q.Level);
    }

    [Fact] public void Fixed_modes_never_adapt_and_unknown_modes_are_ignored()
    {
        var q = new QualityController(); q.SetMode("high", T0); Assert.Equal(4, q.Level);
        for (var i = 0; i < 10; i++) q.OnAck(900, T0.AddSeconds(10 + i * 5));
        Assert.Equal(4, q.Level);
        q.OnStall(T0.AddSeconds(100)); Assert.Equal(4, q.Level);
        q.SetMode("ultra", T0); Assert.Equal("high", q.Mode);
        q.SetMode("auto", T0.AddSeconds(200)); for (var i = 0; i < 3; i++) q.OnAck(900, T0.AddSeconds(210 + i * 2)); Assert.True(q.Level < 4);
    }

    [Fact] public void Stall_steps_down_in_auto_mode_only_once_per_cooldown()
    {
        var q = new QualityController();
        q.OnStall(T0.AddSeconds(5)); Assert.Equal(1, q.Level);
        q.OnStall(T0.AddSeconds(5.3)); Assert.Equal(1, q.Level);
        q.OnStall(T0.AddSeconds(6.5)); Assert.Equal(0, q.Level);
    }

    [Fact] public void Viewer_acks_and_quality_requests_are_validated()
    {
        Assert.True(RemoteRules.IsValid(new RemoteInput("a", Seq: 123)));
        Assert.False(RemoteRules.IsValid(new RemoteInput("a", Seq: -1)));
        Assert.False(RemoteRules.IsValid(new RemoteInput("a", Seq: 5_000_000_000)));
        foreach (var m in new[] { "auto", "low", "balanced", "high", "max" }) Assert.True(RemoteRules.IsValid(new RemoteInput("q", Code: m)));
        Assert.False(RemoteRules.IsValid(new RemoteInput("q", Code: "ultra")));
        Assert.False(RemoteRules.IsValid(new RemoteInput("q", Code: null)));
    }
}
