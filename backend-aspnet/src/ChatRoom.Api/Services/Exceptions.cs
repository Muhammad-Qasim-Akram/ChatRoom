namespace ChatRoom.Api.Services;

// Small exception types that the exception-handling middleware translates into
// the same JSON error shapes DRF produced (400 {field:[msg]} / 401 {detail}).

public class ValidationException : Exception
{
    public IDictionary<string, string[]> Errors { get; }

    public ValidationException(IDictionary<string, string[]> errors)
    {
        Errors = errors;
    }
}

public class UnauthorizedException : Exception
{
    public UnauthorizedException(string detail) : base(detail) { }
}

// For Django views that returned { "error": "<message>" } with a specific status
// (e.g. 404 room not found, 400 emoji required, 403 not your profile).
public class ApiErrorException : Exception
{
    public int StatusCode { get; }
    public string Error { get; }
    public int? RetryAfterSeconds { get; }

    public ApiErrorException(int statusCode, string error, int? retryAfterSeconds = null)
    {
        StatusCode = statusCode;
        Error = error;
        RetryAfterSeconds = retryAfterSeconds;
    }
}