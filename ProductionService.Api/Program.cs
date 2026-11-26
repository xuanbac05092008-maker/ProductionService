using ProductionService.Api.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.OpenApi.Models;
using Mes.Shared.ConfigCenter;
using ProductionService.Api.Extensions;
using ProductionService.Infrastructure;
using ProductionService.Infrastructure.Persistence;

var builder = WebApplication.CreateBuilder(args);
await ConfigCenterBootstrap.ApplyAsync(builder);

builder.Services.AddHttpContextAccessor();
builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new OpenApiInfo { Title = "ProductionService API", Version = "v1" });
    var securityScheme = new OpenApiSecurityScheme
    {
        Name = "Authorization",
        Description = "Nhập 'Bearer {token}' từ IdentityService",
        In = ParameterLocation.Header,
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "Bearer" }
    };
    c.AddSecurityDefinition("Bearer", securityScheme);
    c.AddSecurityRequirement(new OpenApiSecurityRequirement { { securityScheme, new[] { "Bearer" } } });
});

builder.Services.AddProductionAuth(builder.Configuration);
builder.Services.AddProductionPermissions(builder.Configuration); // R13+: policy theo permission / khóa nội bộ
builder.Services.AddProductionInfrastructure(builder.Configuration);
builder.Services.AddTransient<ProductionService.Api.Middleware.ExceptionHandlingMiddleware>();

var app = builder.Build();

app.UseMiddleware<ProductionService.Api.Middleware.ExceptionHandlingMiddleware>();

// Migration là opt-in tường minh (đồng bộ convention WORKFLOW_DB_MIGRATE của WorkflowService).
var migrate = builder.Configuration["PRODUCTION_DB_MIGRATE"];
if (string.Equals(migrate, "true", StringComparison.OrdinalIgnoreCase))
{
    try
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ProductionDbContext>();
        db.Database.Migrate();
    }
    catch (Exception ex)
    {
        app.Logger.LogError(ex, "ProductionService DB migration failed");
    }
}

app.UseSwagger();
app.UseSwaggerUI(c =>
{
    c.SwaggerEndpoint("/swagger/v1/swagger.json", "ProductionService API v1");
    c.ConfigObject.AdditionalItems["persistAuthorization"] = true;
});
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();
app.Run();
