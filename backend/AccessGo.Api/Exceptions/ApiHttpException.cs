namespace AccessGo.Api.Exceptions;

/// <summary>
/// Represents an HTTP error returned with FastAPI-compatible {"detail": "..."} JSON payload.
/// </summary>
public sealed class ApiHttpException(int statusCode, string detail, Exception? innerException = null)
    : Exception(detail, innerException)
{
    public int StatusCode { get; } = statusCode;
    public string Detail { get; } = detail;
}
