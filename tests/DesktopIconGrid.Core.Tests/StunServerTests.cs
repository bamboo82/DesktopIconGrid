using System.Text.Json;
using DesktopIconGrid.Core.Sync;

namespace DesktopIconGrid.Core.Tests;

/// <summary>0.19.0 plan 44 WP5: what the STUN box takes, and what is used when the file holds something else.</summary>
public sealed class StunServerTests
{
    [Theory]
    [InlineData("stun.l.google.com:19302")]
    [InlineData("stun.example.org:3478")]
    [InlineData("localhost:1")]
    [InlineData("192.168.1.10:65535")]
    [InlineData("[2001:db8::1]:3478")]
    [InlineData("a-b.c1:80")]
    public void A_host_and_a_port_are_taken(string text) => Assert.True(SyncSettings.IsStunServer(text));

    [Theory]
    [InlineData("")]
    [InlineData("stun.l.google.com")] // no port
    [InlineData("stun.l.google.com:")]
    [InlineData(":3478")]
    [InlineData("stun:stun.l.google.com:19302")] // a scheme
    [InlineData("stun.l.google.com:0")]
    [InlineData("stun.l.google.com:65536")]
    [InlineData("stun.l.google.com:03478")]
    [InlineData("stun.l.google.com:+80")]
    [InlineData("stun .example.org:3478")]
    [InlineData("stun.example.org:3478/path")]
    [InlineData("-stun.example.org:3478")]
    [InlineData("stun..example.org:3478")]
    [InlineData("2001:db8::1:3478")] // IPv6 without brackets
    [InlineData("[stun.example.org]:3478")]
    [InlineData("ståbi.example.org:3478")]
    public void Anything_else_is_refused(string text) => Assert.False(SyncSettings.IsStunServer(text));

    [Fact]
    public void A_label_of_64_and_a_name_over_253_are_refused()
    {
        Assert.False(SyncSettings.IsStunServer(new string('a', 64) + ".org:3478"));
        Assert.True(SyncSettings.IsStunServer(new string('a', 63) + ".org:3478"));
        Assert.False(SyncSettings.IsStunServer(string.Join('.', Enumerable.Repeat(new string('a', 50), 6)) + ":3478"));
    }

    [Fact]
    public void Absent_is_the_default_empty_is_none_and_a_text_that_is_no_server_is_none()
    {
        Assert.Equal(SyncSettings.DefaultStunServer, new SyncSettings().EffectiveStunServer);
        Assert.Null(new SyncSettings { StunServer = string.Empty }.EffectiveStunServer);
        Assert.Equal("stun.example.org:3478", new SyncSettings { StunServer = " stun.example.org:3478 " }.EffectiveStunServer);
        Assert.Null(new SyncSettings { StunServer = "stun:evil example" }.EffectiveStunServer); // a hand-edited file
        Assert.DoesNotContain("EffectiveStunServer", JsonSerializer.Serialize(new SyncSettings()), StringComparison.Ordinal);
    }
}
