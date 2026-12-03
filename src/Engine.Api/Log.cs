using Microsoft.Extensions.Logging;

namespace Engine.Api;

/// <summary>Every log message of the API.</summary>
internal static partial class Log
{
    [LoggerMessage(
        EventId = 3001,
        Level = LogLevel.Error,
        Message = "{Method} {Path} failed with an exception the API does not map to a client error; the response is the problem {Status} {Code}, with the trace id and no detail")]
    public static partial void UnexpectedFailure(ILogger logger, Exception exception, string method, string path, int status, string code);

    [LoggerMessage(
        EventId = 3002,
        Level = LogLevel.Warning,
        Message = "{Method} {Path}: the uploaded form could not be read because of an I/O error; the response is 400. "
            + "The client can cause it (a body that stops, a line that is too long). If every large upload fails, the host is at fault: "
            + "check its temporary directory (a full disk, a read-only file system, ASPNETCORE_TEMP)")]
    public static partial void UploadUnreadable(ILogger logger, Exception exception, string method, string path);
}
