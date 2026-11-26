using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using ClosedXML.Excel;
using ProductionService.Application.Abstractions.Maintenance;

namespace ProductionService.Infrastructure.Services;

/// <summary>
/// R20a — đọc sheet danh sách máy (mặc định <c>MAY EP NHUA</c> của <c>docs/Q-ONE MES_20270801_REV 00.xlsx</c>) và ghi bảng ra .xlsx.
/// Ánh xạ cột theo tiêu đề, không theo vị trí cố định.
/// </summary>
public class MaintenanceExcel : IMaintenanceExcel
{
    public const string DefaultSheet = "MAY EP NHUA";

    private static readonly Dictionary<string, string[]> HeaderAliases = new()
    {
        ["code"] = new[] { "mã số quản lý", "ma so quan ly", "asset code", "mã quản lý" },
        ["name"] = new[] { "tên thiết bị", "ten thiet bi", "name" },
        ["date"] = new[] { "ngày/tháng/năm", "ngay/thang/nam", "ngày", "received" },
        ["tonnage"] = new[] { "số tấn", "so tan", "tonnage" },
        ["manufacturer"] = new[] { "hãng sản xuất", "hang san xuat", "hãng", "manufacturer" },
        ["model"] = new[] { "chủng loại", "chung loai", "model" },
        ["serial"] = new[] { "serial no.", "serial", "serial number" },
        ["department"] = new[] { "bộ phận quản lý", "bo phan quan ly", "bộ phận", "department" }
    };

    public (IReadOnlyList<AssetImportRow> Rows, IReadOnlyList<ImportError> Errors) ReadAssets(Stream stream, string? sheetName)
    {
        using var workbook = new XLWorkbook(stream);
        var sheet = (!string.IsNullOrWhiteSpace(sheetName) ? workbook.Worksheets.FirstOrDefault(w => w.Name == sheetName) : null)
                    ?? workbook.Worksheets.FirstOrDefault(w => w.Name == DefaultSheet)
                    ?? workbook.Worksheet(1);

        var used = sheet.RangeUsed();
        var errors = new List<ImportError>();
        var rows = new List<AssetImportRow>();
        if (used is null) return (rows, new[] { new ImportError(0, "Sheet rỗng.") });

        // Dòng tiêu đề = dòng đầu tiên chứa cột "Mã số quản lý"
        var headerRow = used.Rows().FirstOrDefault(r => r.Cells().Any(c => Match(c.GetString(), HeaderAliases["code"])));
        if (headerRow is null) return (rows, new[] { new ImportError(0, "Không tìm thấy cột 'Mã số quản lý' — sai mẫu.") });

        var columns = new Dictionary<string, int>();
        foreach (var cell in headerRow.Cells())
            foreach (var (key, aliases) in HeaderAliases)
                if (!columns.ContainsKey(key) && Match(cell.GetString(), aliases))
                    columns[key] = cell.Address.ColumnNumber;

        foreach (var row in sheet.RowsUsed().Where(r => r.RowNumber() > headerRow.RowNumber()))
        {
            string? Text(string key) => columns.TryGetValue(key, out var col) ? row.Cell(col).GetString()?.Trim() : null;

            var code = Text("code");
            var name = Text("name");
            if (string.IsNullOrWhiteSpace(code) && string.IsNullOrWhiteSpace(name)) continue;   // dòng trống
            if (string.IsNullOrWhiteSpace(code))
            {
                errors.Add(new ImportError(row.RowNumber(), "Thiếu mã số quản lý."));
                continue;
            }
            if (string.IsNullOrWhiteSpace(name))
            {
                errors.Add(new ImportError(row.RowNumber(), "Thiếu tên thiết bị."));
                continue;
            }

            DateTimeOffset? received = null;
            if (columns.TryGetValue("date", out var dateCol))
            {
                var cell = row.Cell(dateCol);
                if (cell.DataType == XLDataType.DateTime && cell.GetDateTime() is { } dt)
                    received = new DateTimeOffset(DateTime.SpecifyKind(dt, DateTimeKind.Utc));
                else if (!string.IsNullOrWhiteSpace(cell.GetString())
                         && DateTime.TryParse(cell.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed))
                    received = new DateTimeOffset(parsed, TimeSpan.Zero);
                else if (!string.IsNullOrWhiteSpace(cell.GetString()))
                    errors.Add(new ImportError(row.RowNumber(), $"Ngày không hợp lệ: {cell.GetString()}"));
            }

            decimal? tonnage = null;
            var tonnageText = Text("tonnage");
            if (!string.IsNullOrWhiteSpace(tonnageText) && decimal.TryParse(tonnageText.Replace(",", "."), NumberStyles.Any, CultureInfo.InvariantCulture, out var t))
                tonnage = t;

            rows.Add(new AssetImportRow(row.RowNumber(), code!, name!, Text("manufacturer"), Text("model"), Text("serial"), received, tonnage, Text("department")));
        }
        return (rows, errors);
    }

    public byte[] WriteTable(string sheetName, IReadOnlyList<string> headers, IReadOnlyList<IReadOnlyList<object?>> rows)
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add(string.IsNullOrWhiteSpace(sheetName) ? "Sheet1" : sheetName[..Math.Min(31, sheetName.Length)]);
        for (var c = 0; c < headers.Count; c++)
        {
            sheet.Cell(1, c + 1).Value = headers[c];
            sheet.Cell(1, c + 1).Style.Font.Bold = true;
        }
        for (var r = 0; r < rows.Count; r++)
            for (var c = 0; c < rows[r].Count; c++)
                sheet.Cell(r + 2, c + 1).Value = rows[r][c] switch
                {
                    null => Blank.Value,
                    int i => i,
                    long l => l,
                    double d => d,
                    decimal m => m,
                    bool b => b,
                    DateTimeOffset dto => dto.UtcDateTime,
                    DateOnly d => d.ToDateTime(TimeOnly.MinValue),
                    var other => other.ToString()
                };

        using var ms = new MemoryStream();
        workbook.SaveAs(ms);
        return ms.ToArray();
    }

    private static bool Match(string? text, string[] aliases)
        => !string.IsNullOrWhiteSpace(text) && aliases.Any(a => text.Trim().ToLowerInvariant().StartsWith(a, StringComparison.Ordinal));
}
