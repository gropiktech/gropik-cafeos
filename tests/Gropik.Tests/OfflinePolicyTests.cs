using System.Text.Json;
using Gropik.Core;
using Xunit;

public class OfflinePolicyTests
{
    static readonly DateTimeOffset T = new(2026, 12, 5, 10, 0, 0, TimeSpan.Zero);

    [Fact] public void A_sync_with_no_policy_means_keep_locked()
    {
        var s = new SessionSync(null, null, null, null, null, T);
        Assert.False(s.OfflineFreeUse); Assert.Equal(5, s.OfflineAfterMinutes); Assert.Equal(60, s.OfflineReturnSeconds); Assert.True(s.OfflineNeedsNetwork);
    }

    [Fact] public void The_policy_survives_being_saved_and_read_back_by_the_agent()
    {
        var s = new SessionSync(null, null, null, null, null, T, OfflineFreeUse: true, OfflineAfterMinutes: 12, OfflineReturnSeconds: 90, OfflineNeedsNetwork: false);
        var back = JsonSerializer.Deserialize<SessionSync>(JsonSerializer.Serialize(s))!;
        Assert.True(back.OfflineFreeUse); Assert.Equal(12, back.OfflineAfterMinutes); Assert.Equal(90, back.OfflineReturnSeconds); Assert.False(back.OfflineNeedsNetwork);
    }

    [Fact] public void An_old_saved_state_without_the_policy_still_loads_and_defaults_to_locked()
    {
        var old = "{\"SessionId\":null,\"Phase\":null,\"Mode\":null,\"ActiveEndsAt\":null,\"GraceEndsAt\":null,\"ServerTime\":\"2026-12-05T10:00:00+00:00\"}";
        var s = JsonSerializer.Deserialize<SessionSync>(old)!;
        Assert.False(s.OfflineFreeUse);
    }

    [Fact] public void The_screen_state_carries_the_free_use_flag_for_the_overlay()
    {
        Assert.False(UiStateBuilder.Build(null, T, true, "PC-01").OfflineFree);
        var u = UiStateBuilder.Build(null, T, false, "PC-01", offlineFree: true);
        Assert.True(u.OfflineFree); Assert.False(u.Locked);
        var json = JsonSerializer.Serialize(new PipeMsg("state", u, null), PipeJson.Options);
        Assert.True(JsonSerializer.Deserialize<PipeMsg>(json, PipeJson.Options)!.State!.OfflineFree);
    }
}
