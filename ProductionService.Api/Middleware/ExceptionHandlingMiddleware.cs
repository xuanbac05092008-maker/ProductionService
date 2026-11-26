using System.Net;
using System.Text.Json;

namespace ProductionService.Api.Middleware;

public class ExceptionHandlingMiddleware : IMiddleware
{
    private readonly ILogger<ExceptionHandlingMiddleware> _logger;

    public ExceptionHandlingMiddleware(ILogger<ExceptionHandlingMiddleware> logger) => _logger = logger;

    public async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        try
        {
            await next(context);
        }
        catch (ProductionService.Domain.Entities.ProductionRuleException rex)
        {
            // Lỗi nghiệp vụ có mã (R13+): 422/409/400 body { code, message }
            context.Response.ContentType = "application/json";
            context.Response.StatusCode = rex.Status;
            await context.Response.WriteAsync(JsonSerializer.Serialize(new { code = rex.Code, message = rex.Message, traceId = context.TraceIdentifier }));
        }
        catch (ProductionService.Domain.Entities.MaintenanceRuleException rex)
        {
            context.Response.ContentType = "application/json";
            context.Response.StatusCode = rex.Status;
            await context.Response.WriteAsync(JsonSerializer.Serialize(new { code = rex.Code, message = rex.Message, traceId = context.TraceIdentifier }));
        }
        catch (KeyNotFoundException kex)
        {
            context.Response.ContentType = "application/json";
            context.Response.StatusCode = (int)HttpStatusCode.NotFound;
            await context.Response.WriteAsync(JsonSerializer.Serialize(new { message = kex.Message, traceId = context.TraceIdentifier }));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unhandled exception for {Path}", context.Request.Path);

            context.Response.ContentType = "application/json";
            context.Response.StatusCode = (int)HttpStatusCode.InternalServerError;

            var payload = JsonSerializer.Serialize(new
            {
                message = "An unexpected error occurred.",
                traceId = context.TraceIdentifier
            });
            await context.Response.WriteAsync(payload);
        }
    }
}
