using Gropik.Core;
using Xunit;

public class TelemetryTests
{
    [Theory] [InlineData("lsass", true)] [InlineData("LSASS.EXE", true)] [InlineData("csrss", true)] [InlineData("GropikAgent", true)] [InlineData("", true)] [InlineData("  ", true)]
    [InlineData("valorant", false)] [InlineData("chrome", false)] [InlineData("notepad.exe", false)]
    public void Protected_processes(string name, bool expected) => Assert.Equal(expected, ProcessRules.IsProtected(name));

    [Fact] public void Wol_packet_is_six_ff_then_the_mac_sixteen_times()
    {
        var p = WolPacket.Build("AA:BB:CC:DD:EE:FF")!;
        Assert.Equal(102, p.Length);
        Assert.All(p.Take(6), b => Assert.Equal(0xFF, b));
        for (var r = 0; r < 16; r++) Assert.Equal(new byte[] { 0xAA, 0xBB, 0xCC, 0xDD, 0xEE, 0xFF }, p.Skip(6 + r * 6).Take(6).ToArray());
    }

    [Theory] [InlineData("aabbccddeeff")] [InlineData("AA-BB-CC-DD-EE-FF")] [InlineData("aa:bb:cc:dd:ee:ff")]
    public void Wol_accepts_common_mac_formats(string mac) => Assert.NotNull(WolPacket.Build(mac));

    [Theory] [InlineData("")] [InlineData(null)] [InlineData("AA:BB:CC")] [InlineData("zz:bb:cc:dd:ee:ff")] [InlineData("AA:BB:CC:DD:EE:FF:00")]
    public void Wol_rejects_bad_macs(string? mac) => Assert.Null(WolPacket.Build(mac));

    [Fact] public void Live_numbers_from_a_misbehaving_agent_are_bounded()
    {
        var l = TelemetryRules.Clean(new LiveMsg(250, -5, -1, double.NaN, double.PositiveInfinity, 5_000_000, "Ev\nil\u0007User", -3, 900));
        Assert.Equal(100, l.CpuPercent); Assert.Equal(0, l.RamPercent); Assert.Equal(0, l.RamUsedBytes); Assert.Equal(0, l.NetDownKbps); Assert.Equal(0, l.NetUpKbps);
        Assert.Equal(100000, l.Processes); Assert.Equal(0, l.UptimeSeconds); Assert.Equal(100, l.SystemDiskFreePercent);
        Assert.DoesNotContain('\u0007', l.User!);
    }

    [Fact] public void System_info_is_trimmed_and_cleaned()
    {
        var many = Enumerable.Range(0, 40).Select(i => new DiskInfo("C:" + i, 100, 500)).ToArray();
        var i = TelemetryRules.Clean(new SystemInfoMsg(new string('x', 500), "Windows\u0000 11", "CPU", 8, 16, "GPU", 8, many, Array.Empty<NicInfo>(), DateTimeOffset.UtcNow, "1.0"));
        Assert.Equal(60, i.MachineName.Length); Assert.DoesNotContain('\u0000', i.Os);
        Assert.Equal(16, i.Disks.Length); Assert.All(i.Disks, d => Assert.Equal(100, d.FreeBytes));   // free can never exceed total
    }

    [Fact] public void Command_result_carries_output_and_exit_code()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(new CommandResultMsg(Guid.NewGuid(), false, "Exit code 2", "hello", 2));
        var back = System.Text.Json.JsonSerializer.Deserialize<CommandResultMsg>(json)!;
        Assert.Equal("hello", back.Output); Assert.Equal(2, back.ExitCode);
    }
}
