using System.Text.Json;
using Gropik.Core;
using Xunit;

public class RemoteTests
{
    [Fact] public void Valid_events_pass()
    {
        Assert.True(RemoteRules.IsValid(new RemoteInput("m", 0.5, 0.25)));
        Assert.True(RemoteRules.IsValid(new RemoteInput("d", 0, 1, 2)));
        Assert.True(RemoteRules.IsValid(new RemoteInput("w", Dy: -3)));
        Assert.True(RemoteRules.IsValid(new RemoteInput("k", Code: "KeyA", Down: true)));
        Assert.True(RemoteRules.IsValid(new RemoteInput("c", Down: true)));
    }

    [Fact] public void Out_of_range_or_unknown_events_are_rejected()
    {
        Assert.False(RemoteRules.IsValid(null));
        Assert.False(RemoteRules.IsValid(new RemoteInput("m", 1.1, 0)));
        Assert.False(RemoteRules.IsValid(new RemoteInput("m", -0.1, 0)));
        Assert.False(RemoteRules.IsValid(new RemoteInput("m", double.NaN, 0)));
        Assert.False(RemoteRules.IsValid(new RemoteInput("d", 0, 0, 3)));
        Assert.False(RemoteRules.IsValid(new RemoteInput("w", Dy: 500)));
        Assert.False(RemoteRules.IsValid(new RemoteInput("x")));
        Assert.False(RemoteRules.IsValid(new RemoteInput("k", Code: "MetaLeft")));
        Assert.False(RemoteRules.IsValid(new RemoteInput("k", Code: null)));
    }

    [Theory] [InlineData("KeyA", 0x41, false)] [InlineData("Digit5", 0x35, false)] [InlineData("F1", 0x70, false)] [InlineData("F12", 0x7B, false)]
    [InlineData("ArrowUp", 0x26, true)] [InlineData("Enter", 0x0D, false)] [InlineData("NumpadEnter", 0x0D, true)] [InlineData("Slash", 0xBF, false)]
    public void Key_mapping(string code, int vk, bool ext)
    {
        Assert.True(KeyMap.TryGet(code, out var v, out var e));
        Assert.Equal(vk, v); Assert.Equal(ext, e);
    }

    [Fact] public void Windows_keys_are_not_mapped()
    {
        Assert.False(KeyMap.TryGet("MetaLeft", out _, out _));
        Assert.False(KeyMap.TryGet("OSLeft", out _, out _));
    }

    [Fact] public void Viewer_json_parses_into_input()
    {
        var i = JsonSerializer.Deserialize<RemoteInput>("{\"t\":\"d\",\"x\":0.4,\"y\":0.6,\"button\":1}", PipeJson.Options)!;
        Assert.Equal("d", i.T); Assert.Equal(0.4, i.X); Assert.Equal(1, i.Button); Assert.True(RemoteRules.IsValid(i));
    }

    [Fact] public void Pipe_message_carries_remote_command()
    {
        var cmd = new RemoteCmd("input", Guid.NewGuid(), Input: new RemoteInput("k", Code: "KeyA", Down: true));
        var json = JsonSerializer.Serialize(new PipeMsg("remote", null, null, cmd), PipeJson.Options);
        var back = JsonSerializer.Deserialize<PipeMsg>(json, PipeJson.Options)!;
        Assert.Equal("input", back.Remote!.Action); Assert.Equal("KeyA", back.Remote.Input!.Code);
    }
}
