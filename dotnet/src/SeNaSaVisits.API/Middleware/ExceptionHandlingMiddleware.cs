using System.Text.Json;
using Microsoft.Data.SqlClient;
using SeNaSaVisits.Application.Common;
using SeNaSaVisits.Domain.Exceptions;

namespace SeNaSaVisits.API.Middleware;

public sealed class ExceptionHandlingMiddleware(RequestDelegate next, ILogger<ExceptionHandlingMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await next(context).ConfigureAwait(false);
        }
        catch (ApplicationAuthenticationException)
        {
            await WriteErrorAsync(context, StatusCodes.Status401Unauthorized, "Authentication failed.", true).ConfigureAwait(false);
        }
        catch (ApplicationForbiddenException)
        {
            await WriteErrorAsync(context, StatusCodes.Status403Forbidden, "Forbidden.").ConfigureAwait(false);
        }
        catch (ApplicationNotFoundException)
        {
            await WriteErrorAsync(context, StatusCodes.Status404NotFound, "Resource not found.").ConfigureAwait(false);
        }
        catch (ApplicationConflictException exception)
        {
            await WriteErrorAsync(context, StatusCodes.Status409Conflict, exception.Message).ConfigureAwait(false);
        }
        catch (ApplicationValidationException exception)
        {
            await WriteErrorAsync(context, StatusCodes.Status422UnprocessableEntity, exception.Message).ConfigureAwait(false);
        }
        catch (DomainRuleViolationException exception)
        {
            await WriteErrorAsync(context, StatusCodes.Status422UnprocessableEntity, exception.Message).ConfigureAwait(false);
        }
        catch (UnauthorizedAccessException)
        {
            await WriteErrorAsync(context, StatusCodes.Status401Unauthorized, "Authentication failed.", true).ConfigureAwait(false);
        }
        catch (Exception exception) when (IsPersistenceUnavailable(exception))
        {
            logger.LogError(exception, "Persistence dependency is unavailable. CorrelationId={CorrelationId}", CorrelationId(context));
            await WriteErrorAsync(context, StatusCodes.Status503ServiceUnavailable, "Authentication service temporarily unavailable.", retryAfter: true).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Unhandled API error.");
            await WriteErrorAsync(context, StatusCodes.Status500InternalServerError, "An unexpected error occurred.").ConfigureAwait(false);
        }
    }

    private static async Task WriteErrorAsync(HttpContext context, int statusCode, string detail, bool bearer = false, bool retryAfter = false)
    {
        if (context.Response.HasStarted) return;
        context.Response.StatusCode = statusCode;
        context.Response.ContentType = "application/json";
        if (bearer) context.Response.Headers.WWWAuthenticate = "Bearer";
        if (retryAfter) context.Response.Headers.RetryAfter = "5";
        if (context.Request.Headers.TryGetValue("X-Correlation-ID", out var correlationId) && !string.IsNullOrWhiteSpace(correlationId))
            context.Response.Headers["X-Correlation-ID"] = correlationId.ToString();
        await context.Response.WriteAsync(JsonSerializer.Serialize(new { detail }), context.RequestAborted).ConfigureAwait(false);
    }

    private static bool IsPersistenceUnavailable(Exception exception) => exception switch
    {
        TimeoutException => true,
        SqlException sqlException => sqlException.Errors.Cast<SqlError>().Any(error => error.Number is -2 or 53 or 4060 or 10053 or 10054 or 10060 or 11001),
        _ => exception.InnerException is not null && IsPersistenceUnavailable(exception.InnerException)
    };

    private static string? CorrelationId(HttpContext context) =>
        context.Request.Headers.TryGetValue("X-Correlation-ID", out var value) ? value.ToString() : null;
}
