using System.Text.Json;
using Microsoft.Extensions.Logging;
using ProductionService.Domain.Entities;
using ProductionService.Domain.Interfaces;
using ProductionService.Domain.Services;

namespace ProductionService.Application.Services;

/// <summary>Cấu hình xác nhận sản lượng tự động từ bộ đếm PLC.</summary>
public sealed class AutomaticProductionReportOptions
{
    public bool Enabled { get; set; }

    /// <summary>
    /// Danh sách mã máy Edge được phép tự động xác nhận. Danh sách rỗng luôn chặn để tránh bật nhầm
    /// trên các máy chưa kiểm chứng bộ đếm.
    /// </summary>
    public HashSet<string> MachineCodes { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public interface IAutomaticProductionReporter
{
    Task<bool> TryReportAsync(string machineCode, Guid stationId, RunningOrderRef run, decimal totalDelta, decimal rejectDelta,
        Guid messageId, DateTimeOffset reportedAtUtc, CancellationToken ct = default);
}

/// <summary>
/// Chuyển delta bộ đếm PLC đã gắn đúng WO/công đoạn thành báo cáo sản lượng nguồn Auto.
/// MessageId là khóa idempotent nên bản tin RabbitMQ phát lại không cộng trùng.
/// </summary>
public sealed class AutomaticProductionReportService : IAutomaticProductionReporter
{
    public const string Endpoint = "PLC_AUTO_REPORT";
    public const string SystemUser = "system:plc";

    private readonly IProductionOrderRepository _orders;
    private readonly IWorkOrderExecutionRepository _execution;
    private readonly IInventorySyncRequester? _inventorySync;
    private readonly AutomaticProductionReportOptions _options;
    private readonly ILogger<AutomaticProductionReportService> _logger;

    public AutomaticProductionReportService(IProductionOrderRepository orders, IWorkOrderExecutionRepository execution,
        AutomaticProductionReportOptions options, ILogger<AutomaticProductionReportService> logger,
        IInventorySyncRequester? inventorySync = null)
    {
        _orders = orders;
        _execution = execution;
        _options = options;
        _logger = logger;
        _inventorySync = inventorySync;
    }

    public async Task<bool> TryReportAsync(string machineCode, Guid stationId, RunningOrderRef run, decimal totalDelta, decimal rejectDelta,
        Guid messageId, DateTimeOffset reportedAtUtc, CancellationToken ct = default)
    {
        if (!_options.Enabled || !_options.MachineCodes.Contains(machineCode) || run.OperationId is not { } operationId)
            return false;

        if (await _execution.FindIdempotencyAsync(messageId, Endpoint, DateTimeOffset.MinValue, ct) is not null)
            return false;

        var order = await _orders.GetByIdAsync(run.ProductionOrderId.ToString("D"), ct);
        if (order is null || order.Status != ProductionOrderStatus.InProgress) return false;

        var operations = await _execution.GetOperationsAsync(order.Id, ct);
        var operation = operations.FirstOrDefault(x => x.Id == operationId);
        if (operation is null || operation.Status != OperationStatus.InProgress || operation.StationId != stationId)
            return false;

        var remainingGood = Math.Max(0m, operation.PlannedQty - operation.GoodQty);
        if (remainingGood == 0) return false;

        var safeTotal = Math.Max(0m, totalDelta);
        var safeReject = Math.Min(Math.Max(0m, rejectDelta), safeTotal);
        var rawGood = safeTotal - safeReject;
        var good = Math.Min(rawGood, remainingGood);
        if (good + safeReject == 0) return false;

        if (rawGood > remainingGood)
            _logger.LogWarning("[AUTO_REPORT_OVERRUN] {Machine} WO {OrderNo} công đoạn {OperationId}: PLC tốt {RawGood}, chỉ ghi {Good} còn lại theo kế hoạch",
                machineCode, order.OrderNo, operation.Id, rawGood, good);

        var input = new ReportInput(operation.Id, stationId, null, null, good, safeReject, 0m, null, null,
            $"Tự động từ PLC {machineCode}; message={messageId:D}");
        var report = WorkOrderRules.Report(order, operations, operation, input, SystemUser, reportedAtUtc, ProductionReportSource.Auto);
        var idempotency = new IdempotencyRecord
        {
            Key = messageId,
            Endpoint = Endpoint,
            ResponseJson = JsonSerializer.Serialize(new { reportId = report.Id }),
            CreatedAtUtc = reportedAtUtc
        };

        await _execution.SaveAsync(order, new[] { operation }, newReport: report, idempotency: idempotency, ct: ct);
        if (_inventorySync is not null)
        {
            try
            {
                await _inventorySync.RequestAsync(order.Id, ct);
            }
            catch (Exception ex)
            {
                // Báo cáo sản lượng đã commit; lỗi tạo yêu cầu kho không được làm RabbitMQ phát lại
                // và không được biến một sản lượng hợp lệ thành lỗi xử lý PLC.
                _logger.LogError(ex, "[AUTO_REPORT_INVENTORY_SYNC] Không tạo được yêu cầu đồng bộ kho cho WO {OrderNo}", order.OrderNo);
            }
        }
        return true;
    }
}
