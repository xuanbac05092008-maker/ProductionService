using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ProductionService.Application.Abstractions.Maintenance;
using ProductionService.Application.DTOs.Maintenance;
using ProductionService.Domain.Entities;
using ProductionService.Domain.Services;

namespace ProductionService.Application.Services.Maintenance;

/// <summary>R20a — GS1–GS4: hồ sơ máy sản xuất (<c>equipment_assets</c>) + lịch sử thay đổi.</summary>
public class EquipmentAssetService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly IMaintenanceStore _store;
    private readonly IMaintenanceExcel _excel;
    private readonly TimeProvider _time;

    public EquipmentAssetService(IMaintenanceStore store, IMaintenanceExcel excel, TimeProvider time)
    {
        _store = store;
        _excel = excel;
        _time = time;
    }

    public async Task<PagedResultDto<EquipmentAssetDto>> QueryAsync(AssetQuery query, CancellationToken ct = default)
    {
        var (items, total) = await _store.QueryAssetsAsync(query, ct);
        return new PagedResultDto<EquipmentAssetDto>(items.Select(Map).ToList(), total, query.Page, query.PageSize);
    }

    public async Task<EquipmentAssetDto?> GetAsync(Guid id, CancellationToken ct = default)
        => await _store.GetAssetAsync(id, ct) is { } a ? Map(a) : null;

    /// <summary>GS4 — tài sản đang gắn với một station (ProductionService/AI gọi bằng khóa nội bộ).</summary>
    public async Task<EquipmentAssetDto?> GetByStationAsync(Guid stationId, CancellationToken ct = default)
        => await _store.GetActiveAssetOnStationAsync(stationId, ct) is { } a ? Map(a) : null;

    public async Task<IReadOnlyList<AssetHistoryDto>> GetHistoryAsync(Guid assetId, CancellationToken ct = default)
        => (await _store.GetHistoryAsync(assetId, ct))
            .Select(h => new AssetHistoryDto(h.Id, h.ChangeType, h.Reason, h.ChangedByUserName, h.CreatedAtUtc, h.SnapshotJson)).ToList();

    public async Task<EquipmentAssetDto> CreateAsync(UpsertAssetRequest request, string? userId, string? userName, CancellationToken ct = default)
    {
        var now = _time.GetUtcNow();
        var asset = new EquipmentAsset { Id = Guid.NewGuid(), CreatedAtUtc = now, CreatedByUserId = userId, CreatedByUserName = userName };
        Apply(asset, request, now);

        MaintenanceRules.ValidateAsset(asset, await _store.GetAssetByCodeAsync(asset.AssetCode, ct),
            asset.StationId is { } s ? await _store.GetActiveAssetOnStationAsync(s, ct) : null);

        _store.AddAsset(asset);
        AddHistory(asset, "Created", null, userId, userName, now);
        await _store.SaveChangesAsync(ct);
        return Map(asset);
    }

    public async Task<EquipmentAssetDto?> UpdateAsync(Guid id, UpsertAssetRequest request, string? userId, string? userName, CancellationToken ct = default)
    {
        var asset = await _store.GetAssetAsync(id, ct);
        if (asset is null) return null;
        var now = _time.GetUtcNow();
        Apply(asset, request, now);

        MaintenanceRules.ValidateAsset(asset, await _store.GetAssetByCodeAsync(asset.AssetCode, ct),
            asset.StationId is { } s ? await _store.GetActiveAssetOnStationAsync(s, ct) : null);

        AddHistory(asset, "Updated", null, userId, userName, now);
        await _store.SaveChangesAsync(ct);
        return Map(asset);
    }

    public async Task<bool> DeleteAsync(Guid id, CancellationToken ct = default)
    {
        var asset = await _store.GetAssetAsync(id, ct);
        if (asset is null) return false;
        MaintenanceRules.EnsureDeletable(await _store.HasOpenOrdersAsync(id, ct));
        _store.RemoveAsset(asset);
        await _store.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>GS3 — nhập từ sheet danh sách máy; báo lỗi theo dòng, dòng hợp lệ tạo mới hoặc cập nhật theo mã.</summary>
    public async Task<AssetImportResultDto> ImportAsync(System.IO.Stream stream, string? sheetName, string? userId, string? userName,
        CancellationToken ct = default)
    {
        var now = _time.GetUtcNow();
        var (rows, errors) = _excel.ReadAssets(stream, sheetName);
        var problems = errors.ToList();
        int created = 0, updated = 0;

        foreach (var row in rows)
        {
            try
            {
                var attributes = new Dictionary<string, string>();
                if (row.Tonnage is { } t) attributes["tonnage"] = t.ToString(System.Globalization.CultureInfo.InvariantCulture);
                if (!string.IsNullOrWhiteSpace(row.Department)) attributes["department"] = row.Department!.Trim();

                var existing = await _store.GetAssetByCodeAsync(row.AssetCode, ct);
                var asset = existing ?? new EquipmentAsset { Id = Guid.NewGuid(), CreatedAtUtc = now, CreatedByUserId = userId, CreatedByUserName = userName };
                asset.AssetCode = row.AssetCode;
                asset.Name = row.Name;
                asset.Manufacturer = row.Manufacturer;
                asset.Model = row.Model;
                asset.SerialNumber = row.SerialNumber;
                asset.ReceivedDateUtc = row.ReceivedDateUtc;
                asset.AttributesJson = JsonSerializer.Serialize(Merge(asset.AttributesJson, attributes), Json);
                asset.UpdatedAtUtc = now;

                MaintenanceRules.ValidateAsset(asset, existing, null);
                if (existing is null)
                {
                    _store.AddAsset(asset);
                    created++;
                }
                else updated++;
                AddHistory(asset, existing is null ? "Imported" : "ImportUpdated", null, userId, userName, now);
            }
            catch (MaintenanceRuleException ex)
            {
                problems.Add(new ImportError(row.RowNumber, ex.Message));
            }
        }

        await _store.SaveChangesAsync(ct);
        return new AssetImportResultDto(created, updated, problems.OrderBy(e => e.Row).ToList());
    }

    /// <summary>GS3 — xuất danh sách tài sản.</summary>
    public async Task<byte[]> ExportAsync(AssetQuery query, CancellationToken ct = default)
    {
        var (items, _) = await _store.QueryAssetsAsync(query with { Page = 1, PageSize = int.MaxValue }, ct);
        var headers = new[] { "Mã số quản lý", "Tên thiết bị", "Hãng sản xuất", "Chủng loại", "Serial No.", "Ngày/tháng/Năm", "Trạng thái", "Bộ phận quản lý", "Số tấn" };
        var rows = items.Select(a =>
        {
            var attributes = Parse(a.AttributesJson);
            return (IReadOnlyList<object?>)new object?[]
            {
                a.AssetCode, a.Name, a.Manufacturer, a.Model, a.SerialNumber, a.ReceivedDateUtc, a.Status.ToString(),
                attributes.TryGetValue("department", out var d) ? d : null,
                attributes.TryGetValue("tonnage", out var t) ? t : null
            };
        }).ToList();
        return _excel.WriteTable("assets", headers, rows);
    }

    private void AddHistory(EquipmentAsset asset, string changeType, string? reason, string? userId, string? userName, DateTimeOffset now)
        => _store.AddHistory(new EquipmentAssetHistory
        {
            Id = Guid.NewGuid(),
            AssetId = asset.Id,
            ChangeType = changeType,
            Reason = reason,
            SnapshotJson = JsonSerializer.Serialize(Map(asset), Json),
            ChangedByUserId = userId,
            ChangedByUserName = userName,
            CreatedAtUtc = now
        });

    private static void Apply(EquipmentAsset asset, UpsertAssetRequest r, DateTimeOffset now)
    {
        asset.AssetCode = r.AssetCode?.Trim() ?? "";
        asset.Name = r.Name?.Trim() ?? "";
        asset.StationId = r.StationId;
        asset.EquipmentClassCode = r.EquipmentClassCode;
        asset.Manufacturer = r.Manufacturer;
        asset.Model = r.Model;
        asset.SerialNumber = r.SerialNumber;
        asset.ReceivedDateUtc = r.ReceivedDateUtc;
        asset.CommissionedOn = r.CommissionedOn;
        asset.DepartmentId = r.DepartmentId;
        asset.Location = r.Location;
        asset.UrlImage = r.UrlImage;
        asset.Remarks = r.Remarks;
        asset.IsActive = r.IsActive;
        if (Enum.TryParse<AssetStatus>(r.Status, true, out var status)) asset.Status = status;
        if (r.Attributes is not null) asset.AttributesJson = JsonSerializer.Serialize(r.Attributes, Json);
        asset.UpdatedAtUtc = now;
    }

    private static Dictionary<string, string> Merge(string existingJson, Dictionary<string, string> incoming)
    {
        var merged = Parse(existingJson);
        foreach (var kv in incoming) merged[kv.Key] = kv.Value;
        return merged;
    }

    public static Dictionary<string, string> Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new Dictionary<string, string>();
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, string>>(json, Json) ?? new Dictionary<string, string>();
        }
        catch (JsonException)
        {
            return new Dictionary<string, string>();
        }
    }

    internal static EquipmentAssetDto Map(EquipmentAsset a) => new(a.Id, a.AssetCode, a.Name, a.StationId, a.EquipmentClassCode, a.Manufacturer,
        a.Model, a.SerialNumber, a.ReceivedDateUtc, a.CommissionedOn, a.DepartmentId, a.Location, a.Status.ToString(), a.UrlImage,
        Parse(a.AttributesJson), a.Remarks, a.IsActive, a.CreatedAtUtc, a.UpdatedAtUtc);
}
