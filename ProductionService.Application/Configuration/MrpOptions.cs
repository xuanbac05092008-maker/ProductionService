namespace ProductionService.Application.Configuration;

/// <summary>
/// Cấu hình MRP (Config-Center section "Mrp" của ProductionService).
/// OnInventoryUnavailable — hành vi khi module Kho tắt (InventoryService:BaseUrl trống):
///   - "AssumeZeroStock" (mặc định): MRP coi tồn = 0 → đề xuất dư.
///   - "Block": chặn hẳn chạy MRP, trả lỗi rõ ràng cho người dùng.
/// </summary>
public class MrpOptions
{
    public const string SectionName = "Mrp";
    public const string AssumeZeroStock = "AssumeZeroStock";
    public const string Block = "Block";

    public string OnInventoryUnavailable { get; set; } = AssumeZeroStock;
}
