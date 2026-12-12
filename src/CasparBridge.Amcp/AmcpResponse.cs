namespace CasparBridge.Amcp;

/// <param name="Code">AMCP status code (200, 201, 202, 4xx, 5xx).</param>
/// <param name="StatusLine">The full first line, e.g. "200 CLS OK".</param>
/// <param name="Data">Data lines following the status line (empty for 202 and errors).</param>
public sealed record AmcpResponse(int Code, string StatusLine, IReadOnlyList<string> Data)
{
    public bool IsSuccess => Code is >= 200 and < 300;
}

public class AmcpException : Exception
{
    public AmcpException(string message, Exception? inner = null) : base(message, inner) { }
}

public sealed class AmcpCommandException : AmcpException
{
    public AmcpResponse Response { get; }
    public string Command { get; }

    public AmcpCommandException(string command, AmcpResponse response)
        : base($"AMCP '{command}' failed: {response.StatusLine}")
    {
        Command = command;
        Response = response;
    }
}
