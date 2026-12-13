using System.Net;
using System.Text;
using Gropik.Core;
using Xunit;

public class DiscoveryTests
{
    [Fact] public void Reply_roundtrip()
    {
        Assert.True(DiscoveryProtocol.TryParseReply(DiscoveryProtocol.BuildReply("ADMIN-PC", 5080), out var r));
        Assert.Equal("ADMIN-PC", r.Name); Assert.Equal(5080, r.Port);
    }

    [Theory]
    [InlineData("")] [InlineData("not json")] [InlineData("{\"App\":\"other\",\"V\":1,\"Name\":\"x\",\"Port\":5080}")]
    [InlineData("{\"App\":\"gropik\",\"V\":2,\"Name\":\"x\",\"Port\":5080}")]
    [InlineData("{\"App\":\"gropik\",\"V\":1,\"Name\":\"x\",\"Port\":0}")]
    [InlineData("{\"App\":\"gropik\",\"V\":1,\"Name\":\"\",\"Port\":5080}")]
    public void Bad_replies_are_rejected(string json) =>
        Assert.False(DiscoveryProtocol.TryParseReply(Encoding.UTF8.GetBytes(json), out _));

    [Fact] public void Oversized_reply_is_rejected() =>
        Assert.False(DiscoveryProtocol.TryParseReply(new byte[600], out _));

    [Theory]
    [InlineData("192.168.1.10", "255.255.255.0", "192.168.1.255")]
    [InlineData("10.0.5.7", "255.255.0.0", "10.0.255.255")]
    [InlineData("192.168.1.130", "255.255.255.128", "192.168.1.255")]
    public void Directed_broadcast(string ip, string mask, string expected) =>
        Assert.Equal(IPAddress.Parse(expected), DiscoveryProtocol.DirectedBroadcast(IPAddress.Parse(ip), IPAddress.Parse(mask)));
}

public class FingerprintTests
{
    const string EmptySha256 = "E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855";

    [Fact] public void Hash_of_known_input() => Assert.Equal(EmptySha256, CertFingerprint.FromRaw(Array.Empty<byte>()));
    [Fact] public void Normalize_ignores_colons_spaces_and_case() =>
        Assert.Equal("ABCD12", CertFingerprint.Normalize("ab:cd 12"));
    [Fact] public void Pretty_groups_pairs() => Assert.StartsWith("E3:B0:C4:42:", CertFingerprint.Pretty(EmptySha256));
    [Fact] public void Same_accepts_different_formatting() => Assert.True(CertFingerprint.Same(EmptySha256, CertFingerprint.Pretty(EmptySha256).ToLowerInvariant()));
    [Fact] public void Same_rejects_other_or_truncated_values()
    {
        Assert.False(CertFingerprint.Same(EmptySha256, EmptySha256[..^2] + "00"));
        Assert.False(CertFingerprint.Same(EmptySha256[..32], EmptySha256[..32]));
        Assert.False(CertFingerprint.Same(null, EmptySha256));
    }
    [Fact] public void Reply_carries_fingerprint()
    {
        Assert.True(DiscoveryProtocol.TryParseReply(DiscoveryProtocol.BuildReply("ADMIN-PC", 5443, EmptySha256), out var r));
        Assert.Equal(EmptySha256, r.Fp);
    }
}
