using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using ProductionService.Domain.Interfaces;

namespace ProductionService.Infrastructure.Clients;

/// <summary>
/// Đọc BOM hiệu lực hôm nay từ ConfigService (GET api/boms/active-by-part/{partId}; R46 lọc Status/effectivity).
/// Guard theo pattern WorkflowService: thiếu BaseUrl → trả null (no-op), không ném lỗi.
/// </summary>
public class ConfigServiceBomClient : IBomCatalogClient
{
    private readonly HttpClient _httpClient;
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly string? _baseUrl;

    public ConfigServiceBomClient(HttpClient httpClient, IHttpContextAccessor httpContextAccessor, IConfiguration config)
    {
        _httpClient = httpClient;
        _httpContextAccessor = httpContextAccessor;
        _baseUrl = config["ConfigService:BaseUrl"];

        if (!string.IsNullOrWhiteSpace(_baseUrl))
            _httpClient.BaseAddress = new Uri(_baseUrl.TrimEnd('/'));
    }

    public async Task<BomInfo?> GetActiveBomAsync(Guid partId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(_baseUrl)) return null;
        ForwardBearerToken();

        var response = await _httpClient.GetAsync($"/api/boms/active-by-part/{partId:D}", ct);
        if (!response.IsSuccessStatusCode) return null;

        var dto = await response.Content.ReadFromJsonAsync<BomResponse>(cancellationToken: ct);
        if (dto is null) return null;

        var components = (dto.Lines ?? new List<BomLineResponse>())
            .Where(l => Guid.TryParse(l.ComponentPartId, out _))
            .Select(l => new BomComponent(Guid.Parse(l.ComponentPartId!), l.Quantity, l.ScrapRatePercent,
                string.IsNullOrWhiteSpace(l.UseType) ? "Consumed" : l.UseType, l.AlternateGroup, l.Position))
            .ToList();

        return Guid.TryParse(dto.Id, out var bomId)
            ? new BomInfo(bomId, components)
            : null;
    }

    private void ForwardBearerToken()
    {
        var context = _httpContextAccessor.HttpContext;
        if (context is null) return;

        var token = context.Request.Headers.Authorization.ToString();
        if (string.IsNullOrWhiteSpace(token)) return;
        if (token.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            token = token["Bearer ".Length..].Trim();

        _httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
    }

    private sealed class BomResponse
    {
        public string? Id { get; set; }
        public List<BomLineResponse>? Lines { get; set; }
    }

    private sealed class BomLineResponse
    {
        public string? ComponentPartId { get; set; }
        public decimal Quantity { get; set; }
        public decimal ScrapRatePercent { get; set; }
        public string? UseType { get; set; }
        public string? AlternateGroup { get; set; }
        public int Position { get; set; }
    }
}
