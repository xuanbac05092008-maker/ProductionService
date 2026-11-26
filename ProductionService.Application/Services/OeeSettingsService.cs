using ProductionService.Domain.Entities;
using ProductionService.Domain.Interfaces;
using ProductionService.Domain.Services;

namespace ProductionService.Application.Services;

/// <summary>Nguồn tham số OEE đang áp dụng cho một máy (R13 dừng ngắn/finalize, R16, R21 cảnh báo).</summary>
public interface IOeeSettingsProvider
{
    Task<EffectiveOeeSettings> GetEffectiveAsync(Guid? stationId, CancellationToken ct = default);
}

/// <summary>Chỉ dùng cấu hình <c>Oee:*</c> (test, hoặc khi chưa có bảng).</summary>
public sealed class StaticOeeSettingsProvider : IOeeSettingsProvider
{
    private readonly OeeSettings _fallback;
    public StaticOeeSettingsProvider(OeeRuntimeOptions options) => _fallback = OeeSettingsService.Fallback(options);

    public Task<EffectiveOeeSettings> GetEffectiveAsync(Guid? stationId, CancellationToken ct = default)
        => Task.FromResult(OeeSettingsRules.Resolve(stationId, Array.Empty<OeeSettings>(), _fallback));
}

/// <summary>Bản sao bảng <c>oee_settings</c> dùng chung (singleton), hết hạn sau <see cref="Ttl"/>; PUT/DELETE xóa ngay.</summary>
public sealed class OeeSettingsCache
{
    public static readonly TimeSpan Ttl = TimeSpan.FromSeconds(60);
    private (IReadOnlyList<OeeSettings> Rows, DateTimeOffset LoadedAt)? _entry;

    public IReadOnlyList<OeeSettings>? Get(DateTimeOffset now) => _entry is { } e && now - e.LoadedAt < Ttl ? e.Rows : null;
    public void Set(IReadOnlyList<OeeSettings> rows, DateTimeOffset now) => _entry = (rows, now);
    public void Invalidate() => _entry = null;
}

public sealed record UpdateOeeSettingsRequest(Guid? StationId, decimal? OeeTarget, int MinorStopThresholdSec, int? DowntimeAlertAfterMin,
    int? UnassignedReasonAlertAfterMin, int FinalizeAfterHours);

/// <summary>R32 — PR24: đọc/ghi tham số OEE (mục tiêu, ngưỡng dừng ngắn, cảnh báo, thời gian chốt).</summary>
public class OeeSettingsService : IOeeSettingsProvider
{
    private readonly IOeeSettingsRepository _repository;
    private readonly OeeSettingsCache _cache;
    private readonly OeeSettings _fallback;
    private readonly TimeProvider _time;

    public OeeSettingsService(IOeeSettingsRepository repository, OeeSettingsCache cache, OeeRuntimeOptions options, TimeProvider time)
    {
        _repository = repository;
        _cache = cache;
        _fallback = Fallback(options);
        _time = time;
    }

    internal static OeeSettings Fallback(OeeRuntimeOptions o) => new()
    {
        MinorStopThresholdSec = o.MinorStopThresholdSec,
        FinalizeAfterHours = o.FinalizeAfterHours
    };

    public async Task<EffectiveOeeSettings> GetEffectiveAsync(Guid? stationId, CancellationToken ct = default)
    {
        var now = _time.GetUtcNow();
        var rows = _cache.Get(now);
        if (rows is null)
        {
            rows = await _repository.GetAllAsync(ct);
            _cache.Set(rows, now);
        }
        return OeeSettingsRules.Resolve(stationId, rows, _fallback);
    }

    public async Task<EffectiveOeeSettings> UpdateAsync(UpdateOeeSettingsRequest request, string? userId, CancellationToken ct = default)
    {
        var settings = new OeeSettings
        {
            Id = Guid.NewGuid(),
            StationId = request.StationId,
            OeeTarget = request.OeeTarget,
            MinorStopThresholdSec = request.MinorStopThresholdSec,
            DowntimeAlertAfterMin = request.DowntimeAlertAfterMin,
            UnassignedReasonAlertAfterMin = request.UnassignedReasonAlertAfterMin,
            FinalizeAfterHours = request.FinalizeAfterHours,
            UpdatedAtUtc = _time.GetUtcNow(),
            UpdatedByUserId = userId
        };
        OeeSettingsRules.Validate(settings);
        await _repository.UpsertAsync(settings, ct);
        _cache.Invalidate();
        return await GetEffectiveAsync(request.StationId, ct);
    }

    /// <summary>Bỏ ghi đè của máy → dùng lại mặc định nhà máy.</summary>
    public async Task<bool> ResetAsync(Guid stationId, CancellationToken ct = default)
    {
        var removed = await _repository.DeleteAsync(stationId, ct);
        _cache.Invalidate();
        return removed;
    }
}
