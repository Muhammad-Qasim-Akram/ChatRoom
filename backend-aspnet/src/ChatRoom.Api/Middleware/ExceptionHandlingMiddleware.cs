using Amazon.Runtime;
using ChatRoom.Api.Services;
using ChatRoom.Api.Storage;
using Microsoft.Extensions.Options;

namespace ChatRoom.Api.Middleware;

// Translates our exceptions into the JSON shapes the frontend/DRF clients expect.
// (Django handled this inside DRF's exception handler; in ASP.NET we do it in the
//  middleware pipeline.)
public class ExceptionHandlingMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<ExceptionHandlingMiddleware> _logger;
    private readonly string _bucketName;

    public ExceptionHandlingMiddleware(
        RequestDelegate next,
        ILogger<ExceptionHandlingMiddleware> logger,
        IOptions<StorageOptions> storageOptions)
    {
        _next = next;
        _logger = logger;
        _bucketName = storageOptions.Value.Bucket;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await _next(context);
        }
        catch (ValidationException ex)
        {
            // DRF-style field errors: { "field": ["msg", ...] }
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsJsonAsync(ex.Errors);
        }
        catch (UnauthorizedException ex)
        {
            // SimpleJWT-style: { "detail": "..." } with 401.
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsJsonAsync(new { detail = ex.Message });
        }
        catch (ApiErrorException ex)
        {
            // Django view-style: { "error": "..." } with the view's status code.
            context.Response.StatusCode = ex.StatusCode;
            context.Response.ContentType = "application/json";
            
            if (ex.StatusCode == StatusCodes.Status429TooManyRequests && ex.RetryAfterSeconds.HasValue)
            {
                context.Response.Headers["Retry-After"] = ex.RetryAfterSeconds.Value.ToString();
                await context.Response.WriteAsJsonAsync(new { error = ex.Error, retry_after_seconds = ex.RetryAfterSeconds.Value });
            }
            else
            {
                // Surface any structured details attached to the exception
                // (e.g. reset-password sets Data["reason"] = invalid|used|expired|superseded).
                var body = new Dictionary<string, object?> { ["error"] = ex.Error };
                foreach (System.Collections.DictionaryEntry entry in ex.Data)
                    body[entry.Key.ToString()!] = entry.Value;
                await context.Response.WriteAsJsonAsync(body);
            }
        }
        catch (AmazonServiceException ex)
        {
            await WriteStorageUnavailableAsync(context, ex);
        }
        catch (AmazonClientException ex)
        {
            await WriteStorageUnavailableAsync(context, ex);
        }
        // Anything else bubbles to UseExceptionHandler (500) registered in Program.cs.
    }

    private async Task WriteStorageUnavailableAsync(HttpContext context, Exception exception)
    {
        StorageErrorLog.Log(_logger, _bucketName, "API request", exception);
        context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        context.Response.Headers["Retry-After"] = "60";
        context.Response.ContentType = "application/json";
        await context.Response.WriteAsJsonAsync(new { detail = "File storage is temporarily unavailable" });
    }
}