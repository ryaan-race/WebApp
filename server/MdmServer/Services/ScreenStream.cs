using System.Collections.Concurrent;

namespace MdmServer.Services;

/// <summary>
/// In-memory relay for the live remote-screen feature. Frames are never written to disk and are
/// dropped a few seconds after the agent stops uploading, so this is a transient view, not a recording.
/// Remote view is always transparent: the agent only captures while the phone user has granted an
/// on-screen MediaProjection consent, and Android shows the recording indicator the whole time.
/// </summary>
public class ScreenStream
{
    public record Frame(byte[] Jpeg, DateTime At);

    // How long a frame stays "live" before the viewer is told the feed has stopped.
    static readonly TimeSpan FrameTtl = TimeSpan.FromSeconds(12);

    readonly ConcurrentDictionary<Guid, Frame> _frames = new();

    public void Put(Guid deviceId, byte[] jpeg) => _frames[deviceId] = new Frame(jpeg, DateTime.UtcNow);

    /// <summary>Latest frame if one arrived within the TTL; otherwise null (feed idle/stopped).</summary>
    public Frame? Get(Guid deviceId) =>
        _frames.TryGetValue(deviceId, out var f) && DateTime.UtcNow - f.At < FrameTtl ? f : null;

    public void Clear(Guid deviceId) => _frames.TryRemove(deviceId, out _);
}
