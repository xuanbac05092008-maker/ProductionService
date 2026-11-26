using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using ProductionService.Domain.Interfaces;

namespace ProductionService.Infrastructure.Clients;

/// <summary>
/// Đọc tồn khả dụng từ InventoryService (GET api/stock/level?partId=...).
/// Guard: thiếu BaseUrl → IsConfigured=false; hành vi MRP khi đó do Mrp:OnInventoryUnavailable quyết định.
/// </summary>
public class InventoryStockLevelClient : IStockLevelClient
{
    private readonly HttpClient _httpClient;
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly string? _baseUrl;

    public InventoryStockLevelClient(HttpClient httpClient, IHttpContextAccessor httpContextAccessor, IConfiguration config)
    {
        _httpClient = httpClient;
        _httpContextAccessor = httpContextAccessor;
        _baseUrl = config["InventoryService:BaseUrl"];

        if (!string.IsNullOrWhiteSpace(_baseUrl))
            _httpClient.BaseAddress = new Uri(_baseUrl.TrimEnd('/'));
    }

    public bool IsConfigured => !string.IsNullOrWhiteSpace(_baseUrl);

    public async Task<decimal> GetAvailableAsync(Guid partId, CancellationToken ct = default)
    {
        if (!IsConfigured) return 0m;
        ForwardBearerToken();

        var response = await _httpClient.GetAsync($"/api/stock/level?partId={partId:D}", ct);
        if (!response.IsSuccessStatusCode) return 0m;

        var dto = await response.Content.ReadFromJsonAsync<StockLevelResponse>(cancellationToken: ct);
        return dto?.Available ?? 0m;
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

    private sealed class StockLevelResponse
    {
        public decimal Available { get; set; }
    }
}
