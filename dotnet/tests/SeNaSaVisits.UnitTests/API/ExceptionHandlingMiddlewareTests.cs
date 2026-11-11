using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using SeNaSaVisits.API.Middleware;

namespace SeNaSaVisits.UnitTests.API;

public sealed class ExceptionHandlingMiddlewareTests
{
    [Fact]
    public async Task TimeoutIsMappedTo503WithoutInternalDetailsAndPreservesCorrelation()
    {
        var context = ContextWithCorrelation("corr-503");
        var middleware = new ExceptionHandlingMiddleware(_ => throw new TimeoutException("SQL connection string leaked"), NullLogger<ExceptionHandlingMiddleware>.Instance);

        await middleware.InvokeAsync(context);

        Assert.Equal(StatusCodes.Status503ServiceUnavailable, context.Response.StatusCode);
        Assert.Equal("5", context.Response.Headers.RetryAfter.ToString());
        Assert.Equal("corr-503", context.Response.Headers["X-Correlation-ID"].ToString());
        var body = await ReadBody(context);
        Assert.Contains("Authentication service temporarily unavailable.", body);
        Assert.DoesNotContain("SQL connection string leaked", body);
    }

    [Fact]
    public async Task UnexpectedErrorsRemain500WithoutStackDetails()
    {
        var context = ContextWithCorrelation("corr-500");
        var middleware = new ExceptionHandlingMiddleware(_ => throw new InvalidOperationException("secret implementation detail"), NullLogger<ExceptionHandlingMiddleware>.Instance);

        await middleware.InvokeAsync(context);

        Assert.Equal(StatusCodes.Status500InternalServerError, context.Response.StatusCode);
        Assert.Equal("corr-500", context.Response.Headers["X-Correlation-ID"].ToString());
        var body = await ReadBody(context);
        Assert.Contains("An unexpected error occurred.", body);
        Assert.DoesNotContain("secret implementation detail", body);
        Assert.DoesNotContain("StackTrace", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AuthenticationErrorsRemain401AndDoNotBecome503()
    {
        var context = ContextWithCorrelation(string.Empty);
        var middleware = new ExceptionHandlingMiddleware(_ => throw new SeNaSaVisits.Application.Common.ApplicationAuthenticationException("invalid credentials"), NullLogger<ExceptionHandlingMiddleware>.Instance);

        await middleware.InvokeAsync(context);

        Assert.Equal(StatusCodes.Status401Unauthorized, context.Response.StatusCode);
        Assert.DoesNotContain("invalid credentials", await ReadBody(context));
    }

    private static DefaultHttpContext ContextWithCorrelation(string correlationId)
    {
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();
        context.Request.Headers["X-Correlation-ID"] = correlationId;
        return context;
    }

    private static async Task<string> ReadBody(HttpContext context)
    {
        context.Response.Body.Position = 0;
        using var reader = new StreamReader(context.Response.Body);
        return await reader.ReadToEndAsync();
    }
}
