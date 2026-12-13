using System.Buffers.Binary;

namespace Gropik.Core;

public sealed record FrameTile(ushort X, ushort Y, ushort W, ushort H, byte[] Jpeg);
public sealed record FrameHeader(uint Seq, ushort Width, ushort Height, byte Flags, byte Level, ushort RttMs);
public readonly record struct TileRef(ushort X, ushort Y, ushort W, ushort H, int Offset, int Length);

/// <summary>
/// One video frame on the wire: a small header, then only the screen areas that changed, each as its own JPEG.
/// Layout (little endian): 'G', version, seq u32, width u16, height u16, flags u8, level u8, rtt ms u16, tile count u16,
/// then per tile: x u16, y u16, w u16, h u16, length u32, JPEG bytes. The server checks every frame with TryRead before it
/// forwards it to a browser, so a damaged or hostile PC cannot send the dashboard anything but well-formed frames.
/// </summary>
public static class FramePacket
{
    public const byte Magic = 0x47, Version = 1, FlagFull = 1, FlagRefine = 2;
    public const int HeaderSize = 16, TileHeaderSize = 12, MaxTiles = 4096;

    public static byte[] Write(FrameHeader h, IReadOnlyList<FrameTile> tiles)
    {
        var size = HeaderSize + tiles.Sum(t => TileHeaderSize + t.Jpeg.Length);
        var b = new byte[size];
        b[0] = Magic; b[1] = Version;
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(2), h.Seq);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(6), h.Width); BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(8), h.Height);
        b[10] = h.Flags; b[11] = h.Level;
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(12), h.RttMs); BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(14), (ushort)tiles.Count);
        var o = HeaderSize;
        foreach (var t in tiles)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(o), t.X); BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(o + 2), t.Y);
            BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(o + 4), t.W); BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(o + 6), t.H);
            BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(o + 8), (uint)t.Jpeg.Length);
            t.Jpeg.CopyTo(b, o + TileHeaderSize); o += TileHeaderSize + t.Jpeg.Length;
        }
        return b;
    }

    /// <summary>Strict: every rectangle inside the frame, lengths add up exactly, nothing left over.</summary>
    public static bool TryRead(byte[] d, out FrameHeader header, out List<TileRef> tiles)
    {
        header = null!; tiles = new List<TileRef>();
        if (d.Length < HeaderSize || d[0] != Magic || d[1] != Version) return false;
        var seq = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(2));
        var w = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(6)); var h = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(8));
        var n = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(14));
        if (w == 0 || h == 0 || n > MaxTiles) return false;
        var o = HeaderSize;
        for (var i = 0; i < n; i++)
        {
            if (o + TileHeaderSize > d.Length) return false;
            var x = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(o)); var y = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(o + 2));
            var tw = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(o + 4)); var th = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(o + 6));
            var len = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(o + 8));
            o += TileHeaderSize;
            if (tw == 0 || th == 0 || x + tw > w || y + th > h || len == 0 || len > (uint)(d.Length - o)) return false;
            tiles.Add(new TileRef(x, y, tw, th, o, (int)len)); o += (int)len;
        }
        if (o != d.Length) return false;
        header = new FrameHeader(seq, w, h, d[10], d[11], BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(12)));
        return true;
    }
}

public sealed record QualityLevel(int MaxWidth, int JpegQuality, int Fps);

/// <summary>
/// Picks picture size, JPEG quality and frame rate. In auto mode it steps down quickly when frames take long to reach the viewer
/// and steps up slowly when they arrive fast. Fixed modes (low, balanced, high, max) never change. Time is passed in, so it can be tested.
/// </summary>
public sealed class QualityController
{
    public static readonly QualityLevel[] Ladder =
    {
        new(640, 35, 10), new(960, 45, 15), new(1280, 55, 20), new(1600, 65, 24), new(1920, 75, 30), new(3840, 82, 30),
    };
    public const double DownAboveMs = 220, UpBelowMs = 70;
    static readonly TimeSpan DownCooldown = TimeSpan.FromSeconds(1), UpCooldown = TimeSpan.FromSeconds(3);

    double _ewma = -1; DateTime _lastChange = DateTime.MinValue;
    public string Mode { get; private set; } = "auto";
    public int Level { get; private set; } = 2;
    public QualityLevel Current => Ladder[Level];
    public int RttMs => _ewma < 0 ? 0 : (int)Math.Min(65535, _ewma);

    public void SetMode(string? mode, DateTime now)
    {
        switch (mode)
        {
            case "auto": Mode = "auto"; break;
            case "low": Mode = "low"; Level = 1; break;
            case "balanced": Mode = "balanced"; Level = 2; break;
            case "high": Mode = "high"; Level = 4; break;
            case "max": Mode = "max"; Level = 5; break;
            default: return;
        }
        _lastChange = now;
    }

    /// <summary>rttMs: how long a frame took from being sent to being drawn and acknowledged by the viewer.</summary>
    public void OnAck(double rttMs, DateTime now)
    {
        _ewma = _ewma < 0 ? rttMs : _ewma * 0.7 + rttMs * 0.3;
        if (Mode != "auto") return;
        if (_ewma > DownAboveMs && Level > 0 && now - _lastChange >= DownCooldown) { Level--; _lastChange = now; _ewma = DownAboveMs; }
        else if (_ewma < UpBelowMs && Level < Ladder.Length - 1 && now - _lastChange >= UpCooldown) { Level++; _lastChange = now; }
    }

    /// <summary>Frames are in flight but no acknowledgement has come for a while: the link or the viewer cannot keep up.</summary>
    public void OnStall(DateTime now)
    {
        if (Mode == "auto" && Level > 0 && now - _lastChange >= DownCooldown) { Level--; _lastChange = now; }
    }
}
