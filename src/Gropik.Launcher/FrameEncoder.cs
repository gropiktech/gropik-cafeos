using Gropik.Core;

namespace Gropik.Launcher;

/// <summary>
/// Turns screen captures into video frames. Only the 64-pixel blocks that changed are encoded, and neighbouring blocks in a row are joined,
/// so a mostly still desktop costs almost nothing and the saved bandwidth buys sharper pictures. When more than 60% changed (a game, a video)
/// one whole-frame JPEG is sent instead. When the picture stops moving it is sent once more at high quality, so text is crisp at rest.
/// Frames are never dropped on the way, so the viewer always has a consistent picture; flow control happens before encoding.
/// </summary>
sealed class FrameEncoder
{
    const int Tile = 64, RefineQuality = 88;
    readonly ScreenGrabber _grab = new();
    byte[]? _prev; int _pw, _ph;
    DateTime _lastChange = DateTime.UtcNow, _lastKey = DateTime.MinValue;
    bool _refined = true;
    uint _seq;

    public uint LastSeq => _seq;
    /// <summary>How long the screen has been still (used to slow polling down).</summary>
    public TimeSpan StillFor => DateTime.UtcNow - _lastChange;

    public byte[]? Next(QualityLevel level, byte levelIndex, int rttMs)
    {
        var cap = _grab.Capture(level.MaxWidth);
        if (cap is not { } c) return null;
        var (px, w, h) = c;
        var now = DateTime.UtcNow;
        var sizeChanged = _prev is null || _pw != w || _ph != h;
        var key = sizeChanged || (now - _lastKey).TotalSeconds > 30;      // a full picture now and then, in case the viewer lost one

        List<(int x, int y, int w, int h)> dirty;
        var refine = false;
        if (key) dirty = new() { (0, 0, w, h) };
        else
        {
            dirty = Diff(px, _prev!, w, h);
            if (dirty.Count == 0)
            {
                if (_refined || (now - _lastChange).TotalMilliseconds < 250 || level.JpegQuality >= RefineQuality) return null;
                dirty = new() { (0, 0, w, h) }; refine = true; _refined = true;
            }
            else
            {
                _lastChange = now; _refined = false;
                if (dirty.Sum(r => (long)r.w * r.h) > 0.6 * w * h) dirty = new() { (0, 0, w, h) };
            }
        }

        var full = dirty.Count == 1 && dirty[0] is (0, 0, var fw, var fh) && fw == w && fh == h;
        var quality = refine ? RefineQuality : level.JpegQuality;
        byte[]? packet = null;
        for (var q = quality; q >= 20 && packet is null; q -= 15)           // too big for the link limit: try a lower quality
        {
            var tiles = dirty.Select(r => new FrameTile((ushort)r.x, (ushort)r.y, (ushort)r.w, (ushort)r.h, ScreenGrabber.Jpeg(px, w, r.x, r.y, r.w, r.h, q))).ToList();
            var candidate = FramePacket.Write(new FrameHeader(_seq + 1, (ushort)w, (ushort)h, (byte)((full ? FramePacket.FlagFull : 0) | (refine ? FramePacket.FlagRefine : 0)), levelIndex, (ushort)Math.Clamp(rttMs, 0, 65535)), tiles);
            if (candidate.Length <= RemoteRules.MaxFrameBytes) packet = candidate;
        }
        if (packet is null) return null;                                    // still too big: skip, the next diff will include it

        _seq++; _prev = px; _pw = w; _ph = h;
        if (key) _lastKey = now;
        return packet;
    }

    static List<(int x, int y, int w, int h)> Diff(byte[] a, byte[] b, int w, int h)
    {
        var rects = new List<(int, int, int, int)>();
        for (var ty = 0; ty < h; ty += Tile)
        {
            var th = Math.Min(Tile, h - ty); var run = -1;
            for (var tx = 0; tx < w; tx += Tile)
            {
                var tw = Math.Min(Tile, w - tx); var diff = false;
                for (var r = 0; r < th && !diff; r++)
                {
                    var off = ((ty + r) * w + tx) * 4;
                    if (!a.AsSpan(off, tw * 4).SequenceEqual(b.AsSpan(off, tw * 4))) diff = true;
                }
                if (diff) { if (run < 0) run = tx; }
                else if (run >= 0) { rects.Add((run, ty, tx - run, th)); run = -1; }
            }
            if (run >= 0) rects.Add((run, ty, w - run, th));
        }
        return rects;
    }
}
