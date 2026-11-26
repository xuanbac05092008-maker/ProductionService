namespace ProductionService.Domain.Entities;

public enum MrpRunStatus
{
    Running = 0,
    Completed = 1,
    Failed = 2
}

public enum SuggestionType
{
    /// <summary>Tự sản xuất — sẽ tạo ProductionOrder khi duyệt.</summary>
    Make = 0,
    /// <summary>Mua ngoài — đầu vào cho Purchase Request (ngoài phạm vi v1).</summary>
    Purchase = 1
}

public enum SuggestionStatus
{
    Open = 0,
    Approved = 1,
    Rejected = 2
}

/// <summary>Một lần chạy MRP: demand → đối chiếu BOM (ConfigService) + tồn kho (InventoryService).</summary>
public class MrpRun
{
    public Guid Id { get; set; }
    public DateTimeOffset RunAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public string? RequestedByUserId { get; set; }
    public MrpRunStatus Status { get; set; } = MrpRunStatus.Running;
    public string? Error { get; set; }

    public List<PlannedOrderSuggestion> Suggestions { get; set; } = new();
}

/// <summary>Đề xuất mua/sản xuất sinh ra từ MrpRun.</summary>
public class PlannedOrderSuggestion
{
    public Guid Id { get; set; }
    public Guid MrpRunId { get; set; }
    public Guid PartId { get; set; }
    public SuggestionType Type { get; set; }
    public decimal GrossRequirement { get; set; }
    public decimal AvailableStock { get; set; }
    public decimal NetRequirement { get; set; }
    public DateTimeOffset? DueDateUtc { get; set; }
    public SuggestionStatus Status { get; set; } = SuggestionStatus.Open;
    public Guid? CreatedProductionOrderId { get; set; }
    public string? Note { get; set; }
}
