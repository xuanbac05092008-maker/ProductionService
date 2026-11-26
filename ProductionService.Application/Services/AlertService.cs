using MES.Contracts.Notifications;
using Microsoft.Extensions.Logging;
using ProductionService.Domain.Entities;
using ProductionService.Domain.Interfaces;

namespace ProductionService.Application.Services;

/// <summary>Phát sự kiện cảnh báo lên bus (NotificationService tiêu thụ — R21).</summary>
public interface IAlertPublisher
{
    Task PublishAsync<T>(T message, CancellationToken ct = default) where T : class;
}

/// <summary>Chặn phát trùng trong một cửa sổ (NotificationService còn chống spam lần nữa).</summary>
public sealed class AlertDedup
{
    private readonly Dictionary<string, DateTimeOffset> _sent = new();

    public bool ShouldSend(string key, DateTimeOffset now, TimeSpan window)
    {
        lock (_sent)
        {
            if (_sent.TryGetValue(key, out var last) && now - last < window) return false;
            _sent[key] = now;
            return true;
        }
    }
}

/// <summary>
/// R21 — quét định kỳ (cùng nhịp job OEE) và phát cảnh báo: dừng máy kéo dài, dừng chưa gán lý do,
/// OEE ca dưới mục tiêu. Ngưỡng lấy từ <c>oee_settings</c> theo máy (R32).
/// </summary>
public class AlertService
{
    public static readonly TimeSpan DedupWindow = TimeSpan.FromMinutes(30);

    private readonly IOeeMasterDirectory _master;
    private readonly IEquipmentStateRepository _events;
    private readonly IOeeResultRepository _results;
    private readonly IOeeSettingsProvider _settings;
    private readonly IAlertPublisher _publisher;
    private readonly AlertDedup _dedup;
    private readonly TimeProvider _time;
    private readonly ILogger<AlertService> _logger;

    public AlertService(IOeeMasterDirectory master, IEquipmentStateRepository events, IOeeResultRepository results, IOeeSettingsProvider settings,
        IAlertPublisher publisher, AlertDedup dedup, TimeProvider time, ILogger<AlertService> logger)
    {
        _master = master;
        _events = events;
        _results = results;
        _settings = settings;
        _publisher = publisher;
        _dedup = dedup;
        _time = time;
        _logger = logger;
    }

    /// <summary>Trả về số cảnh báo đã phát.</summary>
    public async Task<int> ScanAsync(CancellationToken ct = default)
    {
        var now = _time.GetUtcNow();
        var stations = (await _master.GetStationsAsync(ct)).Where(s => s.IsOeeTracked).ToList();
        if (stations.Count == 0) return 0;
        var sent = 0;

        foreach (var station in stations)
        {
            var settings = await _settings.GetEffectiveAsync(station.Id, ct);

            // Dừng kéo dài: event Down/Offline đang mở quá ngưỡng
            if (settings.DowntimeAlertAfterMin is { } longMin and > 0)
            {
                var open = (await _events.GetOpenAsync(new[] { station.Id }, ct))
                    .FirstOrDefault(e => e.State is EquipmentState.Down or EquipmentState.Offline);
                if (open is not null && (now - open.StartedAtUtc).TotalMinutes >= longMin
                    && _dedup.ShouldSend($"long:{station.Id:N}:{open.Id:N}", now, DedupWindow))
                {
                    await _publisher.PublishAsync(new DowntimeAlertEvent
                    {
                        EventId = Guid.NewGuid(),
                        StationId = station.Id,
                        StationCode = station.Code,
                        Kind = "Long",
                        StartedAtUtc = open.StartedAtUtc,
                        DurationMin = (int)(now - open.StartedAtUtc).TotalMinutes
                    }, ct);
                    sent++;
                }
            }

            // Dừng chưa gán lý do quá ngưỡng
            if (settings.UnassignedReasonAlertAfterMin is { } unassignedMin and > 0)
            {
                var unassigned = (await _events.QueryAsync(station.Id, now.AddHours(-24), now, null, true, ct))
                    .Where(e => (((e.EndedAtUtc ?? now) - e.StartedAtUtc).TotalMinutes) >= unassignedMin)
                    .OrderByDescending(e => e.StartedAtUtc)
                    .FirstOrDefault();
                if (unassigned is not null && _dedup.ShouldSend($"unassigned:{station.Id:N}:{unassigned.Id:N}", now, DedupWindow))
                {
                    await _publisher.PublishAsync(new DowntimeAlertEvent
                    {
                        EventId = Guid.NewGuid(),
                        StationId = station.Id,
                        StationCode = station.Code,
                        Kind = "UnassignedReason",
                        StartedAtUtc = unassigned.StartedAtUtc,
                        DurationMin = (int)((unassigned.EndedAtUtc ?? now) - unassigned.StartedAtUtc).TotalMinutes
                    }, ct);
                    sent++;
                }
            }

            // OEE ca đã kết thúc dưới mục tiêu
            if (settings.OeeTarget is { } target and > 0)
            {
                foreach (var result in await _results.QueryAsync(new[] { station.Id }, now.AddHours(-24), now, ct))
                {
                    if (result.PeriodEndUtc > now || result.Oee is not { } oee || oee >= target) continue;
                    if (!_dedup.ShouldSend($"oee:{station.Id:N}:{result.ShiftDate:yyyyMMdd}:{result.ShiftConfigId:N}", now, TimeSpan.FromHours(12))) continue;

                    await _publisher.PublishAsync(new OeeBelowTargetEvent
                    {
                        EventId = Guid.NewGuid(),
                        StationId = station.Id,
                        StationCode = station.Code,
                        ShiftDate = result.ShiftDate,
                        ShiftCode = result.ShiftCode,
                        Oee = oee,
                        Target = target,
                        Availability = result.Availability,
                        Effectiveness = result.Effectiveness,
                        QualityRatio = result.QualityRatio
                    }, ct);
                    sent++;
                }
            }
        }

        if (sent > 0) _logger.LogInformation("[R21] Đã phát {Count} cảnh báo", sent);
        return sent;
    }
}
