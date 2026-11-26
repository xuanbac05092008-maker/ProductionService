using System.Net.Http.Headers;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace ProductionService.Api.Security;

/// <summary>
/// Phân quyền theo permission cho endpoint roadmap (R13+). JWT người dùng không mang permission → tra
/// <c>GET api/Auth/me</c> của IdentityService (cache 60 s). Service-to-service dùng header <c>X-Internal-Api-Key</c>;
/// service token (R23) dùng claim <c>scope</c>.
/// </summary>
public static class ProductionPermissions
{
    public const string EquipmentStateRead = "Equipment.State.Read";
    public const string EquipmentStateManage = "Equipment.State.Manage";
    public const string ProductionReport = "Production.Report";
    public const string OeeConfig = "Oee.Config";
    public const string WorkOrdersRead = "WorkOrders.Read";
    public const string WorkOrdersManage = "WorkOrders.Manage";
    public const string OeeRead = "Oee.Read";

    /// <summary>Policy chấp nhận quyền người dùng hoặc khóa nội bộ (PR11 cho ProductionService).</summary>
    public const string EquipmentStateReadOrInternal = "Equipment.State.Read|Internal";
    /// <summary>PR20 — Oee.Read hoặc khóa nội bộ (ProductionService tính giờ chạy, MTBF).</summary>
    public const string OeeReadOrInternal = "Oee.Read|Internal";
    /// <summary>PR25 — Oee.Read hoặc service token scope <c>readonly-aggregate</c> (AIService collector).</summary>
    public const string OeeReadOrAggregateScope = "Oee.Read|scope:readonly-aggregate";
    public const string ReadonlyAggregateScope = "readonly-aggregate";
    public const string AiSignalsRead = "AiSignals.Read";
    public const string AiSignalsFeedback = "AiSignals.Feedback";
    public const string MaintenanceManage = "Maintenance.Manage";
    public const string MaintenanceRead = "Maintenance.Read";
    public const string AssetsRead = "Assets.Read";
    public const string AssetsManage = "Assets.Manage";
    // Labor Management
    public const string LaborRead = "Labor.Read";
    public const string LaborReport = "Labor.Report";
    public const string LaborManage = "Labor.Manage";
    // ERP (ISA-95 Part 5 / B2MML): người dùng có quyền hoặc hệ thống ERP qua X-Internal-Api-Key
    public const string ErpRead = "Erp.Read";
    public const string ErpManage = "Erp.Manage";
    public const string ErpReadOrInternal = "Erp.Read|Internal";
    public const string ErpManageOrInternal = "Erp.Manage|Internal";
    /// <summary>PR32 — chỉ service token của AIService (token người dùng trả 403).</summary>
    public const string AiSignalWriteScope = "scope:ai-signal-write";
    /// <summary>PR36 — quyền AiSignals.Read hoặc scope readonly-aggregate.</summary>
    public const string AiSignalsReadOrAggregateScope = "AiSignals.Read|scope:readonly-aggregate";

    public static IServiceCollection AddProductionPermissions(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddMemoryCache();
        services.AddHttpContextAccessor();
        services.AddHttpClient(nameof(IdentityPermissionLookup), c =>
            c.BaseAddress = new Uri((configuration["IdentityService:BaseUrl"] ?? "http://localhost:5000").TrimEnd('/') + "/"));
        services.AddScoped<IPermissionLookup, IdentityPermissionLookup>();
        services.AddScoped<IAuthorizationHandler, PermissionHandler>();
        services.AddScoped<IAuthorizationHandler, ScopeHandler>();
        services.AddAuthentication()
            .AddScheme<AuthenticationSchemeOptions, InternalApiKeyHandler>(InternalApiKeyHandler.SchemeName, _ => { });

        services.AddAuthorization(o =>
        {
            foreach (var p in new[] { EquipmentStateRead, EquipmentStateManage, ProductionReport, OeeConfig, WorkOrdersRead, WorkOrdersManage, OeeRead, AiSignalsRead, AiSignalsFeedback, MaintenanceRead, MaintenanceManage, AssetsRead, AssetsManage, LaborRead, LaborReport, LaborManage, ErpRead, ErpManage })
                o.AddPolicy(p, b => b.AddRequirements(new PermissionRequirement(p, AllowInternal: false)));
            o.AddPolicy(EquipmentStateReadOrInternal, b => b
                .AddAuthenticationSchemes(JwtBearerDefaults.AuthenticationScheme, InternalApiKeyHandler.SchemeName)
                .AddRequirements(new PermissionRequirement(EquipmentStateRead, AllowInternal: true)));
            o.AddPolicy(OeeReadOrInternal, b => b
                .AddAuthenticationSchemes(JwtBearerDefaults.AuthenticationScheme, InternalApiKeyHandler.SchemeName)
                .AddRequirements(new PermissionRequirement(OeeRead, AllowInternal: true)));
            o.AddPolicy(ErpReadOrInternal, b => b
                .AddAuthenticationSchemes(JwtBearerDefaults.AuthenticationScheme, InternalApiKeyHandler.SchemeName)
                .AddRequirements(new PermissionRequirement(ErpRead, AllowInternal: true)));
            o.AddPolicy(ErpManageOrInternal, b => b
                .AddAuthenticationSchemes(JwtBearerDefaults.AuthenticationScheme, InternalApiKeyHandler.SchemeName)
                .AddRequirements(new PermissionRequirement(ErpManage, AllowInternal: true)));
            o.AddPolicy(OeeReadOrAggregateScope, b => b.AddRequirements(new PermissionRequirement(OeeRead, AllowInternal: false, ReadonlyAggregateScope)));
            // R31
            o.AddPolicy(AiSignalsReadOrAggregateScope, b => b.AddRequirements(new PermissionRequirement(AiSignalsRead, AllowInternal: false, ReadonlyAggregateScope)));
            o.AddPolicy(AiSignalWriteScope, b => b.AddRequirements(new ScopeRequirement("ai-signal-write")));
        });
        return services;
    }
}

/// <param name="Scope">Scope service token (R23) được chấp nhận thay cho permission.</param>
public sealed record PermissionRequirement(string Permission, bool AllowInternal, string? Scope = null) : IAuthorizationRequirement;

/// <summary>Chỉ chấp nhận service token (R23) có scope tương ứng — token người dùng bị từ chối.</summary>
public sealed record ScopeRequirement(string Scope) : IAuthorizationRequirement;

public sealed class ScopeHandler : AuthorizationHandler<ScopeRequirement>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, ScopeRequirement requirement)
    {
        var scopes = context.User.FindAll("scope").SelectMany(c => c.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (scopes.Contains(requirement.Scope, StringComparer.Ordinal)) context.Succeed(requirement);
        return Task.CompletedTask;
    }
}

public interface IPermissionLookup
{
    Task<IReadOnlyCollection<string>> GetPermissionsAsync(string bearerToken, CancellationToken ct);
}

public sealed class IdentityPermissionLookup : IPermissionLookup
{
    private sealed record MeResponse(List<string>? Permissions);

    private readonly IHttpClientFactory _http;
    private readonly IMemoryCache _cache;

    public IdentityPermissionLookup(IHttpClientFactory http, IMemoryCache cache)
    {
        _http = http;
        _cache = cache;
    }

    public async Task<IReadOnlyCollection<string>> GetPermissionsAsync(string bearerToken, CancellationToken ct)
    {
        var key = "perm:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(bearerToken)));
        if (_cache.TryGetValue(key, out IReadOnlyCollection<string>? cached) && cached is not null) return cached;

        using var request = new HttpRequestMessage(HttpMethod.Get, "api/Auth/me");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);
        using var response = await _http.CreateClient(nameof(IdentityPermissionLookup)).SendAsync(request, ct);
        IReadOnlyCollection<string> permissions = response.IsSuccessStatusCode
            ? (await response.Content.ReadFromJsonAsync<MeResponse>(cancellationToken: ct))?.Permissions ?? new List<string>()
            : Array.Empty<string>();
        _cache.Set(key, permissions, TimeSpan.FromSeconds(60));
        return permissions;
    }
}

public sealed class PermissionHandler : AuthorizationHandler<PermissionRequirement>
{
    private readonly IPermissionLookup _lookup;
    private readonly IHttpContextAccessor _accessor;

    public PermissionHandler(IPermissionLookup lookup, IHttpContextAccessor accessor)
    {
        _lookup = lookup;
        _accessor = accessor;
    }

    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, PermissionRequirement requirement)
    {
        if (context.User.Identity?.IsAuthenticated != true && !context.User.HasClaim("internal_service", "true")) return;
        if (requirement.AllowInternal && context.User.HasClaim("internal_service", "true"))
        {
            context.Succeed(requirement);
            return;
        }
        if (context.User.HasClaim("permission", requirement.Permission))
        {
            context.Succeed(requirement);
            return;
        }
        if (requirement.Scope is { } scope && context.User.FindAll("scope")
                .SelectMany(c => c.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Contains(scope, StringComparer.Ordinal))
        {
            context.Succeed(requirement);
            return;
        }
        if (context.User.FindFirst("client_id") is not null) return; // service token: chỉ scope, không có permission

        var header = _accessor.HttpContext?.Request.Headers.Authorization.ToString() ?? "";
        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return;
        var permissions = await _lookup.GetPermissionsAsync(header["Bearer ".Length..].Trim(), _accessor.HttpContext!.RequestAborted);
        if (permissions.Contains(requirement.Permission, StringComparer.OrdinalIgnoreCase))
            context.Succeed(requirement);
    }

    /// <summary>Kiểm thêm một quyền trong action (vd. Oee.Config để sửa ca đã finalize).</summary>
    public static async Task<bool> HasPermissionAsync(HttpContext http, string permission)
    {
        if (http.User.HasClaim("permission", permission)) return true;
        var header = http.Request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return false;
        var lookup = http.RequestServices.GetRequiredService<IPermissionLookup>();
        return (await lookup.GetPermissionsAsync(header["Bearer ".Length..].Trim(), http.RequestAborted))
            .Contains(permission, StringComparer.OrdinalIgnoreCase);
    }
}

/// <summary>Header <c>X-Internal-Api-Key</c> (khóa <c>InternalApi:Key</c> ?? <c>ConfigCenter:InternalApiKey</c>).</summary>
public sealed class InternalApiKeyHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    public const string SchemeName = "InternalApiKey";
    private readonly IConfiguration _configuration;

    public InternalApiKeyHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, IConfiguration configuration)
        : base(options, logger, encoder) => _configuration = configuration;

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue("X-Internal-Api-Key", out var values)) return Task.FromResult(AuthenticateResult.NoResult());
        var provided = values.FirstOrDefault() ?? "";
        var expected = _configuration["InternalApi:Key"] ?? _configuration["ConfigCenter:InternalApiKey"] ?? "";
        if (expected.Length == 0 || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(provided), Encoding.UTF8.GetBytes(expected)))
            return Task.FromResult(AuthenticateResult.Fail("Invalid API key."));
        var identity = new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, "internal-service"), new Claim("internal_service", "true") }, SchemeName);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
    }
}
