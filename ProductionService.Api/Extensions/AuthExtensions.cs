using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;

namespace ProductionService.Api.Extensions;

public static class AuthExtensions
{
    /// <summary>
    /// JWT bearer validation dùng chung khóa/issuer/audience với IdentityService (cấp qua Config-Center).
    /// Ghi chú: chưa tích hợp permission-snapshot như WorkflowService — bổ sung khi service cần policy theo permission.
    /// </summary>
    public static IServiceCollection AddProductionAuth(this IServiceCollection services, IConfiguration configuration)
    {
        var jwtSection = configuration.GetSection("Jwt");
        var signingKey = jwtSection.GetValue<string>("Key")
                         ?? jwtSection.GetValue<string>("SigningKey")
                         ?? throw new InvalidOperationException("Jwt:Key is required (provided via ConfigCenter).");
        var key = Encoding.UTF8.GetBytes(signingKey);

        services.AddAuthentication(options =>
        {
            options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
            options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
        })
        .AddJwtBearer(JwtBearerDefaults.AuthenticationScheme, options =>
        {
            options.RequireHttpsMetadata = !string.Equals(
                Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT"),
                "Development",
                StringComparison.OrdinalIgnoreCase);
            options.SaveToken = true;
            options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuerSigningKey = true,
                IssuerSigningKey = new SymmetricSecurityKey(key),
                ValidateIssuer = true,
                ValidateAudience = true,
                ValidIssuer = jwtSection.GetValue<string>("Issuer") ?? "IdentityServiceDev",
                ValidAudience = jwtSection.GetValue<string>("Audience") ?? "IdentityClientsDev",
                ClockSkew = TimeSpan.FromMinutes(1)
            };
        });

        services.AddAuthorization();
        return services;
    }
}
