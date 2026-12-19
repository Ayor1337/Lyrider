using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using Lyrider.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Lyrider.Tests;

[TestClass]
public sealed class CiderPlaybackSocketTests
{
    // Captured from Cider's Socket.IO stream.
    private const string TimeFrame =
        "42[\"API:Playback\",{\"type\":\"playbackStatus.playbackTimeDidChange\",\"data\":{\"currentPlaybackTime\":70.000998,\"currentPlaybackDuration\":391.404761,\"currentPlaybackTimeRemaining\":321.403763,\"isPlaying\":true,\"anchor\":{\"startEpochMs\":1793876994384,\"endEpochMs\":1793877385789,\"currentTime\":70.000998,\"duration\":391.404761,\"timestamp\":1793877064385,\"rate\":1}}}]";

    [TestMethod]
    public void TryParseTimeEvent_CiderTimeFrame_ReadsPositionAndSampleTime()
    {
        Assert.IsTrue(CiderPlaybackSocket.TryParseTimeEvent(TimeFrame, out var sample));

        Assert.AreEqual(new PlaybackTimeSample(70.000998, 391.404761, true, 1793877064385), sample);
    }

    [TestMethod]
    public void TryParseTimeEvent_OtherFrames_AreIgnored()
    {
        Assert.IsFalse(CiderPlaybackSocket.TryParseTimeEvent("42[\"message\",\"Hello from server\"]", out _));
        Assert.IsFalse(CiderPlaybackSocket.TryParseTimeEvent("42[\"API:Playback\",{\"type\":\"playbackStatus.nowPlayingItemDidChange\",\"data\":{}}]", out _));
        Assert.IsFalse(CiderPlaybackSocket.TryParseTimeEvent("40{\"sid\":\"x\"}", out _));
        Assert.IsFalse(CiderPlaybackSocket.TryParseTimeEvent("42[\"API:Playback\",{", out _));
    }

    [TestMethod]
    public void TryParseTimeEvent_WithoutAnchor_ReportsNoSampleTime()
    {
        const string frame = "42[\"API:Playback\",{\"type\":\"playbackStatus.playbackTimeDidChange\",\"data\":{\"currentPlaybackTime\":1.5,\"currentPlaybackDuration\":200,\"isPlaying\":false}}]";

        Assert.IsTrue(CiderPlaybackSocket.TryParseTimeEvent(frame, out var sample));

        Assert.AreEqual(new PlaybackTimeSample(1.5, 200, false, 0), sample);
    }

    [TestMethod]
    public void AgeAt_RecentSample_ReturnsElapsedTime()
    {
        var sample = new PlaybackTimeSample(70, 391, true, 1_000_000);

        Assert.AreEqual(TimeSpan.FromMilliseconds(40), sample.AgeAt(1_000_040));
    }

    [TestMethod]
    public void AgeAt_ImplausibleTimestamp_FallsBackToZero()
    {
        Assert.AreEqual(TimeSpan.Zero, new PlaybackTimeSample(70, 391, true, 0).AgeAt(1_000_000));
        Assert.AreEqual(TimeSpan.Zero, new PlaybackTimeSample(70, 391, true, 1_000_100).AgeAt(1_000_000));
        Assert.AreEqual(TimeSpan.Zero, new PlaybackTimeSample(70, 391, true, 1_000_000).AgeAt(1_005_000));
    }

    [DataTestMethod]
    [DataRow(null, "40")]
    [DataRow(" ", "40")]
    [DataRow("test-token", "40{\"token\":\"test-token\"}")]
    public void ConnectPacket_Token_IsSentAsConnectAuth(string? token, string expected)
    {
        Assert.AreEqual(expected, CiderPlaybackSocket.ConnectPacket(token));
    }

    [TestMethod]
    [Timeout(15_000)]
    public async Task Reconnect_AfterTokenChange_JoinsAgainWithNewToken()
    {
        var address = new Uri($"http://localhost:{FreePort()}/");
        using var listener = new HttpListener();
        listener.Prefixes.Add(address.AbsoluteUri);
        listener.Start();
        string? token = null;
        using var socket = new CiderPlaybackSocket();
        socket.Start(() => address, () => token);

        using var first = await AcceptAsync(listener);
        Assert.AreEqual("40", await ReadConnectPacketAsync(first));

        token = "test-token";
        socket.Reconnect();

        using var second = await AcceptAsync(listener);
        Assert.AreEqual("40{\"token\":\"test-token\"}", await ReadConnectPacketAsync(second));
    }

    private static int FreePort()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        return ((IPEndPoint)probe.LocalEndpoint).Port;
    }

    private static async Task<WebSocket> AcceptAsync(HttpListener listener)
    {
        var context = await listener.GetContextAsync();
        return (await context.AcceptWebSocketAsync(null)).WebSocket;
    }

    private static async Task<string> ReadConnectPacketAsync(WebSocket server)
    {
        await server.SendAsync(
            Encoding.UTF8.GetBytes("0{\"sid\":\"x\"}"), WebSocketMessageType.Text, true, CancellationToken.None);
        var buffer = new byte[256];
        var result = await server.ReceiveAsync(buffer, CancellationToken.None);
        return Encoding.UTF8.GetString(buffer, 0, result.Count);
    }

    [TestMethod]
    public void SocketUri_HttpBaseAddress_UsesEngineIoWebSocketEndpoint()
    {
        Assert.AreEqual(
            new Uri("ws://localhost:10767/socket.io/?EIO=4&transport=websocket"),
            CiderPlaybackSocket.SocketUri(new Uri("http://localhost:10767/")));
    }
}
