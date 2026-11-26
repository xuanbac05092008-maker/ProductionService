using System;
using System.Collections.Generic;

namespace ProductionService.Domain.Entities;

/// <summary>Trạng thái tài sản (R20a). Không ảnh hưởng OEE — OEE lấy từ sự kiện máy.</summary>
public enum AssetStatus
{
    InService = 0,
    Standby = 1,
    UnderRepair = 2,
    Retired = 3
}

public enum MaintenanceTriggerType
{
    Calendar = 0,
    RunHours = 1
}

public enum MaintenanceOrderType
{
    Preventive = 0,
    Corrective = 1,
    /// <summary>Sinh từ tín hiệu AI (PR35 của ProductionService gọi GS9).</summary>
    Predictive = 2
}

public enum MaintenanceOrderStatus
{
    Open = 0,
    InProgress = 1,
    Done = 2,
    Cancelled = 3
}

/// <summary>Bảng <c>equipment_assets</c> (R20a): hồ sơ máy sản xuất.</summary>
public class EquipmentAsset
{
    public Guid Id { get; set; }
    public string AssetCode { get; set; } = default!;
    public string Name { get; set; } = default!;
    /// <summary>FK logic → ConfigService <c>stations.id</c>; mỗi station tối đa 1 tài sản đang hoạt động.</summary>
    public Guid? StationId { get; set; }
    public string? EquipmentClassCode { get; set; }
    public string? Manufacturer { get; set; }
    public string? Model { get; set; }
    public string? SerialNumber { get; set; }
    public DateTimeOffset? ReceivedDateUtc { get; set; }
    public DateOnly? CommissionedOn { get; set; }
    public Guid? DepartmentId { get; set; }
    public string? Location { get; set; }
    public AssetStatus Status { get; set; } = AssetStatus.InService;
    public string? UrlImage { get; set; }
    /// <summary>Thuộc tính động dạng JSON (số tấn, bộ phận quản lý…).</summary>
    public string AttributesJson { get; set; } = "{}";
    public string? Remarks { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
    public string? CreatedByUserId { get; set; }
    public string? CreatedByUserName { get; set; }
}

/// <summary>Bảng <c>equipment_asset_history</c>: chỉ lưu snapshot sau thay đổi.</summary>
public class EquipmentAssetHistory
{
    public Guid Id { get; set; }
    public Guid AssetId { get; set; }
    public string ChangeType { get; set; } = default!;
    public string SnapshotJson { get; set; } = "{}";
    public string? Reason { get; set; }
    public string? ChangedByUserId { get; set; }
    public string? ChangedByUserName { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
}

/// <summary>Bảng <c>maintenance_plans</c> (R20b): bảo trì phòng ngừa theo lịch hoặc theo giờ chạy.</summary>
public class MaintenancePlan
{
    public Guid Id { get; set; }
    public Guid AssetId { get; set; }
    public string Code { get; set; } = default!;
    public string Name { get; set; } = default!;
    public MaintenanceTriggerType TriggerType { get; set; }
    public int? IntervalDays { get; set; }
    public int? IntervalRunHours { get; set; }
    /// <summary>Số ngày báo trước (chỉ dùng cho <see cref="MaintenanceTriggerType.Calendar"/>).</summary>
    public int LeadDays { get; set; }
    public string? ChecklistJson { get; set; }
    public DateTimeOffset? LastDoneAtUtc { get; set; }
    public DateTimeOffset? NextDueAtUtc { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
}

/// <summary>Bảng <c>maintenance_orders</c> (R20b).</summary>
public class MaintenanceOrder
{
    public Guid Id { get; set; }
    public string OrderNo { get; set; } = default!;
    public Guid AssetId { get; set; }
    /// <summary>Vị trí (station) của tài sản lúc tạo lệnh — để đối chiếu OEE về sau.</summary>
    public Guid? StationIdSnapshot { get; set; }
    public Guid? PlanId { get; set; }
    public MaintenanceOrderType Type { get; set; }
    public MaintenanceOrderStatus Status { get; set; } = MaintenanceOrderStatus.Open;
    public int Priority { get; set; } = 3;
    /// <summary>Hạn theo kế hoạch lúc tạo lệnh (đánh giá đúng hạn/trễ ở GS11).</summary>
    public DateTimeOffset? DueAtUtc { get; set; }
    public DateTimeOffset RequestedAtUtc { get; set; }
    public string? RequestedByUserId { get; set; }
    public string? AssignedToUserId { get; set; }
    public DateTimeOffset? StartedAtUtc { get; set; }
    public DateTimeOffset? CompletedAtUtc { get; set; }
    public string? Findings { get; set; }
    public string? ActionTaken { get; set; }
    public string? ChecklistResultJson { get; set; }
    /// <summary>FK logic → ProductionService <c>equipment_state_events.id</c> (dùng cho MTTR).</summary>
    public Guid? StateEventId { get; set; }
    /// <summary>FK logic → ProductionService <c>ai_signals.id</c>.</summary>
    public Guid? AiSignalId { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
}

/// <summary>Lỗi nghiệp vụ có mã của tài sản/bảo trì; middleware trả <see cref="Status"/> (mặc định 422) body <c>{ code, message }</c>.</summary>
public sealed class MaintenanceRuleException : Exception
{
    public MaintenanceRuleException(string code, string? message = null, int status = 422) : base(message ?? code)
    {
        Code = code;
        Status = status;
    }

    public string Code { get; }
    public int Status { get; }
}
