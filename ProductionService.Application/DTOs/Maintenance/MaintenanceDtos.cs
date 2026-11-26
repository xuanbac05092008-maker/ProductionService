using System;
using System.Collections.Generic;
using ProductionService.Application.Abstractions.Maintenance;

namespace ProductionService.Application.DTOs.Maintenance;

// ── Tài sản (R20a) ──
public sealed record EquipmentAssetDto(Guid Id, string AssetCode, string Name, Guid? StationId, string? EquipmentClassCode, string? Manufacturer,
    string? Model, string? SerialNumber, DateTimeOffset? ReceivedDateUtc, DateOnly? CommissionedOn, Guid? DepartmentId, string? Location,
    string Status, string? UrlImage, IReadOnlyDictionary<string, string> Attributes, string? Remarks, bool IsActive,
    DateTimeOffset CreatedAtUtc, DateTimeOffset UpdatedAtUtc);

public sealed record UpsertAssetRequest(string AssetCode, string Name, Guid? StationId, string? EquipmentClassCode, string? Manufacturer,
    string? Model, string? SerialNumber, DateTimeOffset? ReceivedDateUtc, DateOnly? CommissionedOn, Guid? DepartmentId, string? Location,
    string? Status, string? UrlImage, Dictionary<string, string>? Attributes, string? Remarks, bool IsActive = true);

public sealed record AssetHistoryDto(Guid Id, string ChangeType, string? Reason, string? ChangedByUserName, DateTimeOffset CreatedAtUtc, string SnapshotJson);

public sealed record PagedResultDto<T>(IReadOnlyList<T> Items, int Total, int Page, int PageSize);

public sealed record AssetImportResultDto(int Created, int Updated, IReadOnlyList<ImportError> Errors);

// ── Bảo trì (R20b) ──
public sealed record MaintenancePlanDto(Guid Id, Guid AssetId, string Code, string Name, string TriggerType, int? IntervalDays, int? IntervalRunHours,
    int LeadDays, string? ChecklistJson, DateTimeOffset? LastDoneAtUtc, DateTimeOffset? NextDueAtUtc, bool IsActive);

public sealed record UpsertPlanRequest(Guid AssetId, string Code, string Name, string TriggerType, int? IntervalDays, int? IntervalRunHours,
    int LeadDays, string? ChecklistJson, DateTimeOffset? LastDoneAtUtc, bool IsActive = true);

public sealed record MaintenanceOrderDto(Guid Id, string OrderNo, Guid AssetId, Guid? StationIdSnapshot, Guid? PlanId, string Type, string Status,
    int Priority, DateTimeOffset? DueAtUtc, DateTimeOffset RequestedAtUtc, string? RequestedByUserId, string? AssignedToUserId,
    DateTimeOffset? StartedAtUtc, DateTimeOffset? CompletedAtUtc, string? Findings, string? ActionTaken, Guid? StateEventId, Guid? AiSignalId);

public sealed record CreateOrderRequest(Guid? AssetId, Guid? StationId, Guid? PlanId, string Type, int Priority, Guid? StateEventId, string? Findings,
    string? AssignedToUserId);

/// <summary>GS9 — ProductionService gọi bằng khóa nội bộ khi chuyển tín hiệu AI thành lệnh bảo trì (PR35).</summary>
public sealed record InternalOrderRequest(Guid StationId, string Type, int Priority, Guid AiSignalId, string? Findings);

public sealed record CompleteOrderRequest(string ActionTaken, string? ChecklistResult);

/// <summary>GS10 — mốc lịch gộp bảo trì máy và hiệu chuẩn dụng cụ đo.</summary>
public sealed record MaintenanceCalendarEntryDto(DateOnly Date, string Kind, Guid RefId, string AssetOrGageCode, string Status);

/// <summary>GS12.</summary>
public sealed record ReliabilityDto(int Failures, double? MtbfHours, double? MttrHours, long BreakdownDowntimeSec);
