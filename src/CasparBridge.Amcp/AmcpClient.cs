using System.Globalization;
using System.Net.Sockets;
using System.Text;
using System.Threading.Channels;

namespace CasparBridge.Amcp;

public interface IAmcpClient : IAsyncDisposable
{
    bool IsConnected { get; }
    Task ConnectAsync(string host, int port = AmcpClient.DefaultPort, CancellationToken ct = default);
    Task<AmcpResponse> SendAsync(string command, CancellationToken ct = default);
    Task<IReadOnlyList<MediaFile>> ListMediaAsync(CancellationToken ct = default);
}

/// <summary>
/// Minimal AMCP client. Commands are strictly sequential (one in flight at a time), which keeps
/// response framing trivial:
///   200 → data lines terminated by an empty line,
///   201 → exactly one data line,
///   anything else → status line only.
/// Any stray lines (e.g. extra text after an error) are drained before the next command is sent.
/// A timeout or I/O error drops the connection, because the stream position is then unknown.
/// </summary>
public sealed class AmcpClient : IAmcpClient
{
    public const int DefaultPort = 5250;

    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private TcpClient? _tcp;
    private StreamWriter? _writer;
    private Channel<string>? _lines;
    private CancellationTokenSource? _readerCts;

    public TimeSpan CommandTimeout { get; set; } = TimeSpan.FromSeconds(5);

    public bool IsConnected => _tcp?.Connected == true && _lines?.Reader.Completion.IsCompleted == false;

    /// <summary>Raised for lines received outside of any command's response.</summary>
    public event Action<string>? UnexpectedLine;

    /// <summary>Raised once when an established connection is lost.</summary>
    public event Action<Exception?>? Disconnected;

    public async Task ConnectAsync(string host, int port = DefaultPort, CancellationToken ct = default)
    {
        await _sendLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await ConnectCoreAsync(host, port, ct).ConfigureAwait(false);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    private async Task ConnectCoreAsync(string host, int port, CancellationToken ct)
    {
        await DisconnectAsync().ConfigureAwait(false);

        var tcp = new TcpClient { NoDelay = true };
        try
        {
            await tcp.ConnectAsync(host, port, ct).ConfigureAwait(false);
        }
        catch
        {
            tcp.Dispose();
            throw;
        }

        var stream = tcp.GetStream();
        var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        _writer = new StreamWriter(stream, utf8) { NewLine = "\r\n", AutoFlush = false };
        _lines = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
        _readerCts = new CancellationTokenSource();
        _tcp = tcp;

        _ = ReadLoopAsync(new StreamReader(stream, utf8), _lines.Writer, _readerCts.Token);
    }

    private async Task ReadLoopAsync(StreamReader reader, ChannelWriter<string> output, CancellationToken ct)
    {
        Exception? error = null;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                if (line is null)
                {
                    error = new AmcpException("Connection closed by server.");
                    break;
                }
                await output.WriteAsync(line, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            error = new AmcpException("Connection lost.", ex);
        }
        finally
        {
            output.TryComplete(error);
            reader.Dispose();
            if (!ct.IsCancellationRequested)
                Disconnected?.Invoke(error);
        }
    }

    public async Task<AmcpResponse> SendAsync(string command, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(command);
        if (command.Contains('\r') || command.Contains('\n'))
            throw new ArgumentException("AMCP command must be a single line.", nameof(command));

        await _sendLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var writer = _writer;
            var lines = _lines;
            if (writer is null || lines is null || !IsConnected)
                throw new AmcpException("Not connected.");

            while (lines.Reader.TryRead(out var stray))
                UnexpectedLine?.Invoke(stray);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(CommandTimeout);

            try
            {
                await writer.WriteLineAsync(command.AsMemory(), timeout.Token).ConfigureAwait(false);
                await writer.FlushAsync(timeout.Token).ConfigureAwait(false);
                return await ReadResponseAsync(lines.Reader, timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                await DropConnectionAsync().ConfigureAwait(false);
                throw new AmcpException($"Timeout waiting for response to '{command}'.");
            }
            catch (OperationCanceledException)
            {
                // Caller cancelled mid-command: the response would arrive out of sync.
                await DropConnectionAsync().ConfigureAwait(false);
                throw;
            }
            catch (ChannelClosedException ex)
            {
                await DropConnectionAsync().ConfigureAwait(false);
                throw new AmcpException("Connection lost.", ex.InnerException ?? ex);
            }
            catch (IOException ex)
            {
                await DropConnectionAsync().ConfigureAwait(false);
                throw new AmcpException("Connection lost.", ex);
            }
        }
        finally
        {
            _sendLock.Release();
        }
    }

    private static async Task<AmcpResponse> ReadResponseAsync(ChannelReader<string> reader, CancellationToken ct)
    {
        var status = await reader.ReadAsync(ct).ConfigureAwait(false);
        var code = ParseCode(status);
        var data = new List<string>();

        switch (code)
        {
            case 200:
                while (true)
                {
                    var line = await reader.ReadAsync(ct).ConfigureAwait(false);
                    if (line.Length == 0)
                        break;
                    data.Add(line);
                }
                break;
            case 201:
                data.Add(await reader.ReadAsync(ct).ConfigureAwait(false));
                break;
        }

        return new AmcpResponse(code, status, data);
    }

    private static int ParseCode(string status)
    {
        var s = status.TrimStart('#');
        if (s.Length >= 3 && int.TryParse(s.AsSpan(0, 3), NumberStyles.None, CultureInfo.InvariantCulture, out var code))
            return code;
        throw new AmcpException($"Malformed AMCP status line: '{status}'.");
    }

    /// <summary>Sends a command and throws <see cref="AmcpCommandException"/> on a non-2xx response.</summary>
    public async Task<AmcpResponse> SendCheckedAsync(string command, CancellationToken ct = default)
    {
        var response = await SendAsync(command, ct).ConfigureAwait(false);
        return response.IsSuccess ? response : throw new AmcpCommandException(command, response);
    }

    public async Task<IReadOnlyList<MediaFile>> ListMediaAsync(CancellationToken ct = default)
    {
        var response = await SendCheckedAsync("CLS", ct).ConfigureAwait(false);
        return ClsParser.Parse(response.Data);
    }

    private Task DropConnectionAsync() => DisconnectAsync();

    public Task DisconnectAsync()
    {
        _readerCts?.Cancel();
        _readerCts?.Dispose();
        _readerCts = null;
        _lines?.Writer.TryComplete();
        _lines = null;
        _writer = null;
        _tcp?.Dispose();
        _tcp = null;
        return Task.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await DisconnectAsync().ConfigureAwait(false);
        _sendLock.Dispose();
    }
}
