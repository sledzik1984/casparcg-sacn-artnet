namespace CasparBridge.Amcp;

/// <summary>
/// One entry of a CLS response.
/// Example line (CasparCG 2.5.1):
/// <c>"001_TEST/001_1920_1080_30FPS"  MOVIE  15205573 20261212185206 642 1/30</c>
/// </summary>
/// <param name="Name">Clip name as Caspar reports it: path relative to the media folder,
/// '/' separators, no extension, upper case. Use it verbatim in PLAY/LOAD.</param>
public sealed record MediaFile(
    string Name,
    string Type,
    long Size,
    DateTime? Modified,
    long Frames,
    string FrameRate);
