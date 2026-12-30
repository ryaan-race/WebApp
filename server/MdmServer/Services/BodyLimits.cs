using Microsoft.AspNetCore.Http.Metadata;

namespace MdmServer.Services;

/// <summary>Request size limits. Everything gets <see cref="Default"/>; upload endpoints opt in to more.</summary>
public static class BodyLimits
{
    const long MB = 1024 * 1024;
    public const long Default = 2 * MB;      // a check-in with a full app inventory is well under this
    public const long Image = 5 * MB;        // screen frames (4 MB) and logos (2 MB), plus form overhead
    public const long Content = 101 * MB;    // content library files are capped at 100 MB
    public const long Apk = 512 * MB;

    record Limit(long? MaxRequestBodySize) : IRequestSizeLimitMetadata;

    /// <summary>Raises the request size limit for one endpoint. Authorization still runs before the body is read.</summary>
    public static RouteHandlerBuilder MaxBody(this RouteHandlerBuilder b, long bytes) => b.WithMetadata(new Limit(bytes));
}
