using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using ProductionService.Domain.Interfaces;
using ProductionService.Domain.Services;

namespace ProductionService.Infrastructure.Clients;

/// <summary>
/// R14 — đọc routing hiện hành (GET api/Routings/{id}) khi release WO, chuyển tiếp token người dùng
/// (theo mẫu <see cref="ConfigServiceBomClient"/>). Thiếu <c>ConfigService:BaseUrl</c> → <see cref="IsConfigured"/> = false.
/// </summary>
public class ConfigServiceRoutingClient : IRoutingClient
{
    private readonly HttpClient _httpClient;
    private readonly IHttpContextAccessor _httpContextAccessor;

    public ConfigServiceRoutingClient(HttpClient httpClient, IHttpContextAccessor httpContextAccessor, IConfiguration config)
    {
        _httpClient = httpClient;
        _httpContextAccessor = httpContextAccessor;
        var baseUrl = config["ConfigService:BaseUrl"];
        IsConfigured = !string.IsNullOrWhiteSpace(baseUrl);
        if (IsConfigured) _httpClient.BaseAddress = new Uri(baseUrl!.TrimEnd('/') + "/");
    }

    public bool IsConfigured { get; }

    public async Task<IReadOnlyList<RoutingStepInfo>?> GetStepsAsync(Guid routingId, CancellationToken ct = default)
    {
        if (!IsConfigured) return null;

        using var request = new HttpRequestMessage(HttpMethod.Get, $"api/Routings/{routingId:D}");
        var token = _httpContextAccessor.HttpContext?.Request.Headers.Authorization.ToString();
        if (!string.IsNullOrWhiteSpace(token) && token.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token["Bearer ".Length..].Trim());

        using var response = await _httpClient.SendAsync(request, ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();

        var dto = await response.Content.ReadFromJsonAsync<RoutingResponse>(cancellationToken: ct);
        return (dto?.Steps ?? new List<RoutingStepResponse>())
            .Where(s => Guid.TryParse(s.Id, out _) && Guid.TryParse(s.OperationId, out _))
            .Select(s => new RoutingStepInfo(Guid.Parse(s.Id!), s.StepNo, Guid.Parse(s.OperationId!),
                Guid.TryParse(s.StationId, out var st) ? st : null,
                s.SetupTimeMinutes, s.CycleTimeSeconds, s.YieldPercent))
            .ToList();
    }

    private sealed class RoutingResponse
    {
        public List<RoutingStepResponse>? Steps { get; set; }
    }

    private sealed class RoutingStepResponse
    {
        public string? Id { get; set; }
        public int StepNo { get; set; }
        public string? OperationId { get; set; }
        public string? StationId { get; set; }
        public decimal SetupTimeMinutes { get; set; }
        public decimal CycleTimeSeconds { get; set; }
        public decimal YieldPercent { get; set; } = 100m;
    }
}
