using CasparBridge.Amcp;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace CasparBridge.Core.Media;

/// <summary>Holds the current <see cref="MediaIndex"/> and refreshes it from CLS.</summary>
public sealed class MediaLibrary
{
    private readonly IAmcpClient _amcp;
    private readonly ILogger _log;
    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private volatile MediaIndex _current = MediaIndex.Empty;
    private IReadOnlyList<MediaFile> _lastFiles = [];

    public MediaLibrary(IAmcpClient amcp, ILogger<MediaLibrary>? log = null)
    {
        _amcp = amcp;
        _log = (ILogger?)log ?? NullLogger.Instance;
    }

    public MediaIndex Current => _current;

    /// <summary>Raised after a refresh that changed the listing.</summary>
    public event Action<MediaIndex>? Changed;

    public async Task<MediaIndex> RefreshAsync(CancellationToken ct = default)
    {
        await _refreshLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var files = await _amcp.ListMediaAsync(ct).ConfigureAwait(false);
            if (files.SequenceEqual(_lastFiles))
                return _current;

            var index = MediaIndex.Build(files);
            _lastFiles = files;
            _current = index;

            _log.LogInformation("Indeks mediów: {Banks} banków, {Clips} klipów, {Issues} problemów",
                index.Banks.Count, index.Banks.Values.Sum(b => b.Slots.Count), index.Issues.Count);
            foreach (var issue in index.Issues)
                _log.LogWarning("Media: {Issue}", issue.Description);

            Changed?.Invoke(index);
            return index;
        }
        finally
        {
            _refreshLock.Release();
        }
    }
}
