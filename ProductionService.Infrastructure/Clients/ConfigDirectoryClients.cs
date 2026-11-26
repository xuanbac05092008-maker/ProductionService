using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using ProductionService.Domain.Interfaces;
using ProductionService.Domain.Services;

namespace ProductionService.Infrastructure.Clients;

/// <summary>
/// ConfigService nội bộ (header X-Internal-Api-Key): CF4 mã máy Edge → station, CF10 danh mục lý do dừng.
/// Cache 5 phút (quy tắc 1). Thiếu <c>ConfigService:BaseUrl</c> → không ánh xạ được (message bị bỏ qua, có metric).
/// </summary>
public class ConfigDirectoryClient : IStationDirectory, ILossReasonDirectory, IOeeMasterDirectory, IPartDirectory
{
    public static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(5);

    private sealed record StationLookup(string Id);
    private sealed record PartRow(string? Id, string? Code, string? PartNo);
    private sealed record LossReasonRow(Guid Id, int LossCategory, bool IsManualEntryAllowed, bool IsActive, bool IsPlanned, string? Code, string? Name);

    private readonly HttpClient _http;
    private readonly IMemoryCache _cache;
    private readonly bool _configured;

    public ConfigDirectoryClient(HttpClient http, IMemoryCache cache, IConfiguration config)
    {
        _http = http;
        _cache = cache;
        var baseUrl = config["ConfigService:BaseUrl"];
        _configured = !string.IsNullOrWhiteSpace(baseUrl);
        if (_configured) _http.BaseAddress = new Uri(baseUrl!.TrimEnd('/') + "/");
        var key = config["InternalApi:Key"] ?? config["ConfigCenter:InternalApiKey"];
        if (!string.IsNullOrWhiteSpace(key) && !_http.DefaultRequestHeaders.Contains("X-Internal-Api-Key"))
            _http.DefaultRequestHeaders.Add("X-Internal-Api-Key", key);
    }

    public async Task<Guid?> ResolveByEdgeCodeAsync(string machineCode, CancellationToken ct = default)
    {
        if (!_configured) return null;
        return await _cache.GetOrCreateAsync("station:" + machineCode, async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = CacheTtl;
            using var response = await _http.GetAsync($"api/Stations/internal/by-edge-code/{Uri.EscapeDataString(machineCode)}", ct);
            if (response.StatusCode == HttpStatusCode.NotFound) return (Guid?)null;
            response.EnsureSuccessStatusCode();
            var dto = await response.Content.ReadFromJsonAsync<StationLookup>(cancellationToken: ct);
            return Guid.TryParse(dto?.Id, out var id) ? id : null;
        });
    }

    public async Task<LossReasonInfo?> GetAsync(Guid id, CancellationToken ct = default)
    {
        if (!_configured) return null;
        var all = await _cache.GetOrCreateAsync("loss-reasons", async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = CacheTtl;
            var rows = await _http.GetFromJsonAsync<List<LossReasonRow>>("api/loss-reasons/internal", ct) ?? new();
            return rows.ToDictionary(r => r.Id, r => new LossReasonInfo(r.Id, (LossCategory)r.LossCategory, r.IsManualEntryAllowed, r.IsActive, r.IsPlanned, r.Code, r.Name));
        });
        return all is not null && all.TryGetValue(id, out var info) ? info : null;
    }

    // ── R16: cây thiết bị, khung ca (CF9), PRI (CF14) ──
    private sealed record StationRow(string Id, string? Code, string Name, string? ParentId, int EquipmentLevel, bool IsOeeTracked);
    private sealed record BreakRow(DateTimeOffset StartUtc, DateTimeOffset EndUtc, bool IsPlannedDowntime);
    private sealed record WindowRow(Guid ShiftConfigId, string? ShiftCode, DateOnly ShiftDate, DateTimeOffset StartUtc, DateTimeOffset EndUtc, List<BreakRow>? Breaks);
    private sealed record PriRow(decimal PriSec);

    public async Task<IReadOnlyList<StationInfo>> GetStationsAsync(CancellationToken ct = default)
    {
        if (!_configured) return Array.Empty<StationInfo>();
        return await _cache.GetOrCreateAsync("stations:all", async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = CacheTtl;
            var rows = await _http.GetFromJsonAsync<List<StationRow>>("api/Stations/internal", ct) ?? new();
            return (IReadOnlyList<StationInfo>)rows
                .Where(r => Guid.TryParse(r.Id, out _))
                .Select(r => new StationInfo(Guid.Parse(r.Id), r.Code, r.Name, Guid.TryParse(r.ParentId, out var p) ? p : null,
                    (EquipmentLevel)r.EquipmentLevel, r.IsOeeTracked))
                .ToList();
        }) ?? Array.Empty<StationInfo>();
    }

    public async Task<IReadOnlyList<ShiftWindow>> GetPlannedWindowsAsync(Guid stationId, DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        if (!_configured) return Array.Empty<ShiftWindow>();
        return await _cache.GetOrCreateAsync($"windows:{stationId}:{from:yyyyMMdd}:{to:yyyyMMdd}", async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = CacheTtl;
            var rows = await _http.GetFromJsonAsync<List<WindowRow>>(
                $"api/shift-configs/internal/planned-windows?stationId={stationId:D}&from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}", ct) ?? new();
            return (IReadOnlyList<ShiftWindow>)rows.Select(w => new ShiftWindow(w.ShiftConfigId, w.ShiftCode, w.ShiftDate, w.StartUtc, w.EndUtc,
                (w.Breaks ?? new()).Select(b => new BreakWindow(b.StartUtc, b.EndUtc, b.IsPlannedDowntime)).ToList())).ToList();
        }) ?? Array.Empty<ShiftWindow>();
    }

    /// <summary>ERP (R45): Part theo Id hoặc mã/PartNo từ <c>GET api/Parts/internal</c> (cache 5 phút).</summary>
    public async Task<Guid?> ResolvePartIdAsync(string codeOrId, CancellationToken ct = default)
    {
        if (Guid.TryParse(codeOrId, out var direct)) return direct;
        if (!_configured) return null;
        var index = await _cache.GetOrCreateAsync("parts-by-code", async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = CacheTtl;
            var rows = await _http.GetFromJsonAsync<List<PartRow>>("api/Parts/internal", ct) ?? new();
            return PartCodeIndex.Build(rows.Select(r => (r.Id, r.Code, r.PartNo)));
        });
        return index?.Resolve(codeOrId);
    }

    public async Task<decimal?> GetPriSecAsync(Guid stationId, Guid partId, DateOnly at, CancellationToken ct = default)
    {
        if (!_configured) return null;
        return await _cache.GetOrCreateAsync($"pri:{stationId}:{partId}:{at:yyyyMMdd}", async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = CacheTtl;
            using var response = await _http.GetAsync(
                $"api/ideal-cycle-times/internal/resolve?stationId={stationId:D}&partId={partId:D}&at={at:yyyy-MM-dd}", ct);
            if (response.StatusCode == HttpStatusCode.NotFound) return (decimal?)null;
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<PriRow>(cancellationToken: ct))?.PriSec;
        });
    }
}

/// <summary>
/// Tra Part theo mã từ hệ ngoài (ERP). ConfigService trả mã hiển thị kèm tiền tố cấu hình
/// (vd. <c>PART-PN-1002</c> với mã lưu <c>PN-1002</c>), nên chấp nhận cả mã hiển thị, mã bỏ tiền tố và PartNo.
/// Khớp chính xác được ưu tiên; mã bỏ tiền tố trùng nhau giữa nhiều Part thì bỏ (không đoán).
/// </summary>
public sealed class PartCodeIndex
{
    private readonly Dictionary<string, Guid> _exact = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Guid?> _unprefixed = new(StringComparer.OrdinalIgnoreCase);

    public static PartCodeIndex Build(IEnumerable<(string? Id, string? Code, string? PartNo)> rows)
    {
        var index = new PartCodeIndex();
        foreach (var (rawId, code, partNo) in rows)
        {
            if (!Guid.TryParse(rawId, out var id)) continue;
            if (!string.IsNullOrWhiteSpace(code))
            {
                var c = code.Trim();
                index._exact.TryAdd(c, id);
                var dash = c.IndexOf('-');
                if (dash > 0 && dash < c.Length - 1)
                {
                    var suffix = c[(dash + 1)..];
                    index._unprefixed[suffix] = index._unprefixed.TryGetValue(suffix, out var existing) && existing != id ? null : id;
                }
            }
            if (!string.IsNullOrWhiteSpace(partNo)) index._exact.TryAdd(partNo.Trim(), id);
        }
        return index;
    }

    public Guid? Resolve(string code)
    {
        var key = code.Trim();
        if (_exact.TryGetValue(key, out var id)) return id;
        return _unprefixed.TryGetValue(key, out var fallback) ? fallback : null;
    }
}
