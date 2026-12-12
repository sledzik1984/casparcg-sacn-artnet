using System.Net;
using System.Net.Sockets;
using System.Text;
using CasparBridge.Amcp;

namespace CasparBridge.Tests;

/// <summary>Runs the client against a scripted fake AMCP server on loopback.</summary>
public sealed class AmcpClientTests : IAsyncLifetime
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly AmcpClient _client = new() { CommandTimeout = TimeSpan.FromSeconds(2) };
    private TcpClient? _serverSide;
    private StreamReader? _serverIn;
    private Stream? _serverOut;

    public async Task InitializeAsync()
    {
        _listener.Start();
        var port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        var accept = _listener.AcceptTcpClientAsync();
        await _client.ConnectAsync("127.0.0.1", port);
        _serverSide = await accept;
        _serverOut = _serverSide.GetStream();
        _serverIn = new StreamReader(_serverOut, Encoding.UTF8);
    }

    public async Task DisposeAsync()
    {
        await _client.DisposeAsync();
        _serverSide?.Dispose();
        _listener.Stop();
    }

    /// <summary>Answers the next command with <paramref name="reply"/> (raw, \r\n line endings).</summary>
    private async Task<string> ServeAsync(string reply)
    {
        var command = await _serverIn!.ReadLineAsync() ?? throw new InvalidOperationException("client closed");
        var bytes = Encoding.UTF8.GetBytes(reply);
        await _serverOut!.WriteAsync(bytes);
        return command;
    }

    [Fact]
    public async Task Cls_200_multiline()
    {
        var server = ServeAsync(
            "200 CLS OK\r\n" +
            "\"001_TEST/001_1920_1080_30FPS\"  MOVIE  15205573 20261212185206 642 1/30\r\n" +
            "\"001_TEST/002_UHD_3840_2160_25FPS\"  MOVIE  25993679 20261212185158 301 1/25\r\n" +
            "\r\n");

        var media = await _client.ListMediaAsync();

        Assert.Equal("CLS", await server);
        Assert.Equal(2, media.Count);
        Assert.Equal("001_TEST/002_UHD_3840_2160_25FPS", media[1].Name);
    }

    [Fact]
    public async Task Response_201_reads_one_line()
    {
        var server = ServeAsync("201 VERSION OK\r\n2.5.1 Stable\r\n");

        var response = await _client.SendAsync("VERSION");

        await server;
        Assert.Equal(201, response.Code);
        Assert.Equal(["2.5.1 Stable"], response.Data);
    }

    [Fact]
    public async Task Response_202_has_no_data_and_next_command_stays_in_sync()
    {
        var s1 = ServeAsync("202 PLAY OK\r\n");
        var r1 = await _client.SendAsync("PLAY 1-10 \"001_TEST/001_1920_1080_30FPS\"");
        Assert.StartsWith("PLAY 1-10", await s1);
        Assert.Equal(202, r1.Code);
        Assert.Empty(r1.Data);

        var s2 = ServeAsync("201 VERSION OK\r\n2.5.1\r\n");
        var r2 = await _client.SendAsync("VERSION");
        await s2;
        Assert.Equal(["2.5.1"], r2.Data);
    }

    [Fact]
    public async Task Error_with_trailing_text_is_drained_before_next_command()
    {
        var stray = new List<string>();
        _client.UnexpectedLine += stray.Add;

        var s1 = ServeAsync("400 ERROR\r\nFOO NOT IMPLEMENTED\r\n");
        var r1 = await _client.SendAsync("FOO");
        await s1;
        Assert.Equal(400, r1.Code);
        Assert.False(r1.IsSuccess);

        await Task.Delay(100); // let the trailing line arrive

        var s2 = ServeAsync("202 STOP OK\r\n");
        var r2 = await _client.SendAsync("STOP 1-10");
        await s2;
        Assert.Equal(202, r2.Code);
        Assert.Equal(["FOO NOT IMPLEMENTED"], stray);
    }

    [Fact]
    public async Task SendChecked_throws_on_error()
    {
        var server = ServeAsync("404 PLAY FAILED\r\n");

        var ex = await Assert.ThrowsAsync<AmcpCommandException>(() => _client.SendCheckedAsync("PLAY 1-10 \"MISSING\""));

        await server;
        Assert.Equal(404, ex.Response.Code);
    }

    [Fact]
    public async Task Timeout_drops_connection()
    {
        _client.CommandTimeout = TimeSpan.FromMilliseconds(200);

        await Assert.ThrowsAsync<AmcpException>(() => _client.SendAsync("VERSION"));

        Assert.False(_client.IsConnected);
    }

    [Fact]
    public async Task Server_close_raises_disconnected()
    {
        var disconnected = new TaskCompletionSource<Exception?>();
        _client.Disconnected += e => disconnected.TrySetResult(e);

        _serverSide!.Dispose();

        var completed = await Task.WhenAny(disconnected.Task, Task.Delay(2000));
        Assert.Same(disconnected.Task, completed);
        Assert.False(_client.IsConnected);
    }

    [Fact]
    public async Task Rejects_multiline_command() =>
        await Assert.ThrowsAsync<ArgumentException>(() => _client.SendAsync("PLAY 1-10\r\nCLEAR 1"));
}
