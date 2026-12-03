using System.Net;
using System.Net.Sockets;
using System.Text;
using Newtonsoft.Json.Linq;
using SmartTool;
using Xunit;

namespace VioletToolBox.Tests;

/// <summary>
/// R3P2P offline fixtures for the DowngradeTool socket protocol path. The handshake
/// entry point accepts a hardcoded loopback host, so the internal stream protocol
/// helpers are exercised directly against <see cref="MemoryStream"/> and a
/// loopback <see cref="TcpListener"/> on an ephemeral port. No real device or external
/// network is contacted.
/// </summary>
public sealed class R3P2PSocketHandshakeTests
{
    private const int GhostMagicLength = 8;
    private const int GhostHeaderLength = 24;

    // ── ADB stream protocol helpers ──────────────────────────────────────

    [Fact]
    public async Task ReceiveExactAsync_PeerClosed_ThrowsIOException()
    {
        await Assert.ThrowsAsync<IOException>(() =>
            InvokeReceiveExactAsync(new MemoryStream(Array.Empty<byte>()), 4));
    }

    [Fact]
    public async Task ReceiveExactAsync_HalfFrame_ThrowsIOException()
    {
        var stream = new MemoryStream(new byte[] { 1, 2, 3 });

        await Assert.ThrowsAsync<IOException>(() =>
            InvokeReceiveExactAsync(stream, 8));
    }

    [Fact]
    public async Task ReceiveExactAsync_NegativeLength_ThrowsArgumentOutOfRange()
    {
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            InvokeReceiveExactAsync(new MemoryStream(), -1));
    }

    [Fact]
    public async Task SendAdbRequestAsync_WritesHexLengthPrefixAndPayload()
    {
        const string payload = "host:transport-any";
        var stream = new MemoryStream();

        await InvokeSendAdbRequestAsync(stream, payload);

        var bytes = stream.ToArray();
        string hexLength = Encoding.ASCII.GetString(bytes, 0, 4);
        Assert.Equal(payload.Length.ToString("x4"), hexLength);
        Assert.Equal(payload, Encoding.UTF8.GetString(bytes, 4, bytes.Length - 4));
    }

    [Fact]
    public async Task ReadAdbStatusAsync_Okay_Completes()
    {
        var stream = new MemoryStream(Encoding.ASCII.GetBytes("OKAY"));

        await InvokeReadAdbStatusAsync(stream);
    }

    [Fact]
    public async Task ReadAdbStatusAsync_Fail_ThrowsWithRemoteMessage()
    {
        var body = Encoding.ASCII.GetBytes("boom");
        var stream = new MemoryStream(BuildAdbFail("FAIL", body));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            InvokeReadAdbStatusAsync(stream));

        Assert.Contains("boom", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReadAdbStatusAsync_UnknownStatus_ThrowsInvalidOperation()
    {
        var stream = new MemoryStream(Encoding.ASCII.GetBytes("QQQQ"));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            InvokeReadAdbStatusAsync(stream));

        Assert.Contains("未知 ADB 状态", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SendSyncPacketAsync_WritesIdentAndLittleEndianLength()
    {
        var stream = new MemoryStream();

        await InvokeSendSyncPacketAsync(stream, "DATA", 5);

        var bytes = stream.ToArray();
        Assert.Equal("DATA", Encoding.ASCII.GetString(bytes, 0, 4));
        Assert.Equal(5, BitConverter.ToInt32(bytes, 4));
    }

    [Fact]
    public async Task ReadSyncStatusAsync_Okay_Completes()
    {
        var stream = new MemoryStream(BuildSyncStatus("OKAY", Array.Empty<byte>()));

        await InvokeReadSyncStatusAsync(stream);
    }

    [Fact]
    public async Task ReadSyncStatusAsync_Fail_ThrowsWithRemoteMessage()
    {
        var body = Encoding.ASCII.GetBytes("boom");
        var stream = new MemoryStream(BuildSyncStatus("FAIL", body));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            InvokeReadSyncStatusAsync(stream));

        Assert.Contains("boom", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReadSyncStatusAsync_UnknownIdent_ThrowsInvalidOperation()
    {
        var stream = new MemoryStream(BuildSyncStatus("QQQQ", Array.Empty<byte>()));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            InvokeReadSyncStatusAsync(stream));

        Assert.Contains("未知 SYNC", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReadSyncStatusAsync_OversizeLength_ThrowsInvalidOperation()
    {
        var stream = new MemoryStream(BuildSyncStatus("FAIL", new byte[65537]));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            InvokeReadSyncStatusAsync(stream));

        Assert.Contains("长度非法", ex.Message, StringComparison.Ordinal);
    }

    // ── GhostPID socket frame parser ─────────────────────────────────────

    [Fact]
    public void SockRecv_ValidFrame_ReturnsParsedObject()
    {
        var (listener, server, serverStream, client, clientStream) = CreateLoopback();
        try
        {
            byte[] body = Encoding.UTF8.GetBytes("{}");
            serverStream.Write(BuildGhostFrame(body, (ulong)body.Length));
            serverStream.Flush();

            var result = InvokeSockRecv(new DowngradeTool(_ => { }), clientStream, 5);

            Assert.NotNull(result);
        }
        finally
        {
            CleanupLoopback(listener, server, client);
        }
    }

    [Fact]
    public void SockRecv_MagicMismatch_ReturnsNull()
    {
        var (listener, server, serverStream, client, clientStream) = CreateLoopback();
        try
        {
            byte[] body = Encoding.UTF8.GetBytes("{}");
            serverStream.Write(BuildGhostFrame(body, (ulong)body.Length, magic: new byte[8]));
            serverStream.Flush();

            var result = InvokeSockRecv(new DowngradeTool(_ => { }), clientStream, 5);

            Assert.Null(result);
        }
        finally
        {
            CleanupLoopback(listener, server, client);
        }
    }

    [Fact]
    public void SockRecv_OversizeDeclaredLength_ReturnsNull()
    {
        var (listener, server, serverStream, client, clientStream) = CreateLoopback();
        try
        {
            serverStream.Write(BuildGhostFrame(Array.Empty<byte>(), 17UL * 1024 * 1024));
            serverStream.Flush();

            var result = InvokeSockRecv(new DowngradeTool(_ => { }), clientStream, 5);

            Assert.Null(result);
        }
        finally
        {
            CleanupLoopback(listener, server, client);
        }
    }

    [Fact]
    public void SockRecv_PeerHalfHeaderThenClose_ReturnsNull()
    {
        var (listener, server, serverStream, client, clientStream) = CreateLoopback();
        try
        {
            byte[] frame = BuildGhostFrame(Array.Empty<byte>(), 0);
            serverStream.Write(frame, 0, 10);
            serverStream.Flush();
            server.Client.Shutdown(SocketShutdown.Send);

            var result = InvokeSockRecv(new DowngradeTool(_ => { }), clientStream, 5);

            Assert.Null(result);
        }
        finally
        {
            CleanupLoopback(listener, server, client);
        }
    }

    [Fact]
    public void SockRecv_InvalidJsonBody_ReturnsNull()
    {
        var (listener, server, serverStream, client, clientStream) = CreateLoopback();
        try
        {
            byte[] body = Encoding.UTF8.GetBytes("xx");
            serverStream.Write(BuildGhostFrame(body, (ulong)body.Length));
            serverStream.Flush();

            var result = InvokeSockRecv(new DowngradeTool(_ => { }), clientStream, 5);

            Assert.Null(result);
        }
        finally
        {
            CleanupLoopback(listener, server, client);
        }
    }

    [Fact]
    public void SockSend_WritesMagicHeaderAndJsonBody()
    {
        var (listener, server, serverStream, client, clientStream) = CreateLoopback();
        try
        {
            InvokeSockSend(new DowngradeTool(_ => { }), clientStream, 40000, "{\"probe\":1}");

            byte[] header = ReadExact(serverStream, GhostHeaderLength);
            Assert.Equal("GhostPID", Encoding.ASCII.GetString(header, 0, GhostMagicLength));
            ulong declaredLength = ReadBeUInt64(header, 16);
            byte[] bodyBytes = ReadExact(serverStream, (int)declaredLength);

            JObject body = JObject.Parse(Encoding.UTF8.GetString(bodyBytes));
            Assert.Equal(40000, body["cmdId"]!.Value<int>());
        }
        finally
        {
            CleanupLoopback(listener, server, client);
        }
    }

    // ── Handshake entry point over loopback ───────────────────────────────

    [Fact]
    public async Task ConnectAuth_PeerClosesImmediately_AuthFailureIsClassified()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var scenario = Task.Run(async () =>
        {
            var server = await listener.AcceptTcpClientAsync();
            server.Close();
        });

        Exception? ex = RecordAuthFailure(new DowngradeTool(_ => { }), port);

        await scenario;
        listener.Stop();

        Assert.NotNull(ex);
        Assert.Contains("30000", ex!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ConnectAuth_HalfFrameThenPeerShutdown_AuthFailsAndProductionClosesSocket()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var scenario = Task.Run(async () =>
        {
            using var server = await listener.AcceptTcpClientAsync();
            await using var stream = server.GetStream();
            byte[] frame = BuildGhostFrame(Array.Empty<byte>(), 0);
            await stream.WriteAsync(frame.AsMemory(0, 10));
            await stream.FlushAsync();
            server.Client.Shutdown(SocketShutdown.Send);

            var buffer = new byte[1];
            return await stream.ReadAsync(buffer);
        });

        Exception? ex = RecordAuthFailure(new DowngradeTool(_ => { }), port);
        int eof = await scenario;
        listener.Stop();

        Assert.NotNull(ex);
        Assert.Contains("30000", ex!.Message, StringComparison.Ordinal);
        Assert.Equal(0, eof);
    }

    [Fact]
    public async Task ConnectAuth_OversizeFrame_AuthFailureIsClassified()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var scenario = Task.Run(async () =>
        {
            using var server = await listener.AcceptTcpClientAsync();
            await using var stream = server.GetStream();
            await stream.WriteAsync(BuildGhostFrame(Array.Empty<byte>(), 17UL * 1024 * 1024));
            await stream.FlushAsync();
            server.Client.Shutdown(SocketShutdown.Send);
        });

        Exception? ex = RecordAuthFailure(new DowngradeTool(_ => { }), port);
        await scenario;
        listener.Stop();

        Assert.NotNull(ex);
        Assert.Contains("30000", ex!.Message, StringComparison.Ordinal);
    }

    // ── Direct seam helpers ──────────────────────────────────────────────

    private static Task<byte[]> InvokeReceiveExactAsync(Stream stream, int length)
        => DowngradeTool.ReceiveExactAsync(stream, length);

    private static Task InvokeSendAdbRequestAsync(Stream stream, string payload)
        => DowngradeTool.SendAdbRequestAsync(stream, payload);

    private static Task InvokeReadAdbStatusAsync(Stream stream)
        => DowngradeTool.ReadAdbStatusAsync(stream);

    private static Task InvokeSendSyncPacketAsync(Stream stream, string ident, int length)
        => DowngradeTool.SendSyncPacketAsync(stream, ident, length);

    private static Task InvokeReadSyncStatusAsync(Stream stream)
        => DowngradeTool.ReadSyncStatusAsync(stream);

    private static JObject? InvokeSockRecv(DowngradeTool tool, NetworkStream stream, int timeoutSec)
        => tool.SockRecv(stream, timeoutSec);

    private static void InvokeSockSend(DowngradeTool tool, NetworkStream stream, int cmd, string extra)
        => tool.SockSend(stream, cmd, extra);

    private static Exception? RecordAuthFailure(DowngradeTool tool, int port)
    {
        try
        {
            tool.SocketConnectAndAuth(port);
            return null;
        }
        catch (Exception ex)
        {
            return ex;
        }
    }

    // ── Frame byte builders ──────────────────────────────────────────────

    private static byte[] BuildAdbFail(string status, byte[] body)
    {
        var hex = body.Length.ToString("x4");
        var bytes = new List<byte>();
        bytes.AddRange(Encoding.ASCII.GetBytes(status));
        bytes.AddRange(Encoding.ASCII.GetBytes(hex));
        bytes.AddRange(body);
        return bytes.ToArray();
    }

    private static byte[] BuildSyncStatus(string ident, byte[] body)
    {
        var bytes = new List<byte>();
        bytes.AddRange(Encoding.ASCII.GetBytes(ident));
        bytes.AddRange(BitConverter.GetBytes(body.Length));
        bytes.AddRange(body);
        return bytes.ToArray();
    }

    private static byte[] BuildGhostFrame(byte[] body, ulong bodyLength, byte[]? magic = null)
    {
        var header = new byte[GhostHeaderLength];
        Array.Copy(magic ?? Encoding.ASCII.GetBytes("GhostPID"), 0, header, 0, GhostMagicLength);
        WriteBeInt32(header, 8, 2);
        WriteBeInt32(header, 12, 3000);
        WriteBeUInt64(header, 16, bodyLength);

        var frame = new byte[header.Length + body.Length];
        Array.Copy(header, 0, frame, 0, header.Length);
        Array.Copy(body, 0, frame, header.Length, body.Length);
        return frame;
    }

    private static void WriteBeInt32(byte[] buffer, int offset, int value)
    {
        Span<byte> span = buffer.AsSpan(offset, 4);
        if (BitConverter.IsLittleEndian)
        {
            span[0] = (byte)(value >> 24);
            span[1] = (byte)(value >> 16);
            span[2] = (byte)(value >> 8);
            span[3] = (byte)value;
        }
        else
        {
            BitConverter.TryWriteBytes(span, value);
        }
    }

    private static void WriteBeUInt64(byte[] buffer, int offset, ulong value)
    {
        Span<byte> span = buffer.AsSpan(offset, 8);
        if (BitConverter.IsLittleEndian)
        {
            for (int i = 0; i < 8; i++)
            {
                span[i] = (byte)(value >> (56 - i * 8));
            }
        }
        else
        {
            BitConverter.TryWriteBytes(span, value);
        }
    }

    private static ulong ReadBeUInt64(byte[] buffer, int offset)
    {
        if (BitConverter.IsLittleEndian)
        {
            ulong value = 0;
            for (int i = 0; i < 8; i++)
            {
                value = (value << 8) | buffer[offset + i];
            }

            return value;
        }

        return BitConverter.ToUInt64(buffer, offset);
    }

    private static byte[] ReadExact(NetworkStream stream, int length)
    {
        var buffer = new byte[length];
        int offset = 0;
        while (offset < length)
        {
            int read = stream.Read(buffer, offset, length - offset);
            if (read == 0)
            {
                throw new EndOfStreamException("Loopback stream closed before the expected frame arrived.");
            }

            offset += read;
        }

        return buffer;
    }

    private static (TcpListener Listener, TcpClient Server, NetworkStream ServerStream, TcpClient Client, NetworkStream ClientStream)
        CreateLoopback()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var client = new TcpClient();
        client.Connect(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
        var server = listener.AcceptTcpClient();
        server.ReceiveTimeout = 3000;
        return (listener, server, server.GetStream(), client, client.GetStream());
    }

    private static void CleanupLoopback(TcpListener listener, TcpClient server, TcpClient client)
    {
        server.Close();
        client.Close();
        listener.Stop();
    }
}
