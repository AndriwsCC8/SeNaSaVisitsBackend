using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace SeNaSaVisits.API.Health;

internal static class DatabaseHealthEndpoint
{
    internal const string CheckName = "sql-server";

    internal static async Task<IResult> GetAsync(
        HealthCheckService checks, HttpContext context, CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";
        var report = await checks.CheckHealthAsync(check => check.Name == CheckName, cancellationToken)
            .ConfigureAwait(false);
        var available = report.Entries.TryGetValue(CheckName, out var entry) && entry.Status == HealthStatus.Healthy;
        var body = new DatabaseHealthResponse(available ? "ok" : "degraded", "ok",
            available ? "ok" : "unavailable", "SeNaSa Visits API");
        return Results.Json(body, statusCode: available ? StatusCodes.Status200OK : StatusCodes.Status503ServiceUnavailable);
    }
}

internal sealed record DatabaseHealthResponse(string Status, string Api, string Database, string Service);
