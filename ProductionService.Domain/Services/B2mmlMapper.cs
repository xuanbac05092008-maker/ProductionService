using System.Globalization;
using System.Xml.Linq;
using ProductionService.Domain.Entities;

namespace ProductionService.Domain.Services;

/// <summary>Một yêu cầu sản xuất đọc từ B2MML ProductionSchedule (ISA-95 Part 5 / MESA B2MML V0600).</summary>
public sealed record ErpProductionRequest(string Id, string MaterialCode, decimal Quantity, string? Unit,
    int? Priority, DateTimeOffset? EarliestStartUtc, DateTimeOffset? DueUtc, string? Description);

/// <summary>
/// Chuyển đổi B2MML (XML) ⇄ mô hình MES. Chấp nhận có hoặc không namespace <see cref="Namespace"/>.
/// Nhận: <c>ProductionSchedule/ProductionRequest</c>; Gửi: <c>ProductionPerformance/ProductionResponse</c>.
/// </summary>
public static class B2mmlMapper
{
    public static readonly XNamespace Namespace = "http://www.mesa.org/xml/B2MML";
    public const int MaxRequests = 500;

    /// <summary>Đọc lịch sản xuất; lỗi từng yêu cầu được gom vào <paramref name="errors"/> (ID: lý do).</summary>
    public static IReadOnlyList<ErpProductionRequest> ParseProductionSchedule(string xml, List<string> errors)
    {
        XDocument doc;
        try
        {
            // Chặn DTD/thực thể ngoài (XXE) và giới hạn kích thước tài liệu.
            var settings = new System.Xml.XmlReaderSettings
            {
                DtdProcessing = System.Xml.DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = 5_000_000
            };
            using var reader = System.Xml.XmlReader.Create(new StringReader(xml), settings);
            doc = XDocument.Load(reader, LoadOptions.None);
        }
        catch (System.Xml.XmlException ex)
        {
            throw new ProductionRuleException("B2MML_INVALID_XML", $"XML không hợp lệ: {ex.Message}", 400);
        }
        if (doc.Root is null || doc.Root.Name.LocalName != "ProductionSchedule")
            throw new ProductionRuleException("B2MML_ROOT_EXPECTED", "Phần tử gốc phải là ProductionSchedule.", 400);

        var requests = doc.Root.Elements().Where(e => e.Name.LocalName == "ProductionRequest").ToList();
        if (requests.Count > MaxRequests)
            throw new ProductionRuleException("B2MML_TOO_MANY_REQUESTS", $"Tối đa {MaxRequests} ProductionRequest mỗi lần.", 422);

        var result = new List<ErpProductionRequest>();
        foreach (var r in requests)
        {
            var id = Text(r, "ID");
            if (string.IsNullOrWhiteSpace(id) || id.Length > 50)
            {
                errors.Add("?: ProductionRequest thiếu ID hoặc ID dài hơn 50 ký tự.");
                continue;
            }
            var segment = Child(r, "SegmentRequirement");
            var produced = segment?.Elements().FirstOrDefault(e => e.Name.LocalName is "MaterialProducedRequirement" or "MaterialRequirement");
            var material = produced is null ? null : Text(produced, "MaterialDefinitionID");
            var quantityEl = produced is null ? null : Child(produced, "Quantity");
            var qtyText = quantityEl is null ? null : Text(quantityEl, "QuantityString");
            if (string.IsNullOrWhiteSpace(material))
            {
                errors.Add($"{id}: thiếu MaterialDefinitionID.");
                continue;
            }
            if (!decimal.TryParse(qtyText, NumberStyles.Number, CultureInfo.InvariantCulture, out var qty) || qty <= 0)
            {
                errors.Add($"{id}: Quantity phải là số > 0.");
                continue;
            }

            int? priority = int.TryParse(Text(r, "Priority"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var p)
                ? Math.Clamp(p, 1, 5) : null;
            result.Add(new ErpProductionRequest(id.Trim(), material.Trim(), qty, quantityEl is null ? null : Text(quantityEl, "UnitOfMeasure"),
                priority, Time(segment, "EarliestStartTime"), Time(segment, "LatestEndTime"), Text(r, "Description")));
        }
        return result;
    }

    /// <summary>Báo cáo thực hiện: mỗi lệnh một ProductionResponse với sản lượng tốt/phế/làm lại.</summary>
    public static string BuildProductionPerformance(IEnumerable<ProductionOrder> orders, DateTimeOffset publishedUtc, string performanceId)
    {
        XNamespace ns = Namespace;
        var root = new XElement(ns + "ProductionPerformance",
            new XElement(ns + "ID", performanceId),
            new XElement(ns + "PublishedDate", Iso(publishedUtc)));

        foreach (var o in orders)
        {
            var segment = new XElement(ns + "SegmentResponse",
                new XElement(ns + "ID", o.OrderNo + "-1"),
                new XElement(ns + "ActualStartTime", o.ActualStartUtc is { } s ? Iso(s) : null),
                new XElement(ns + "ActualEndTime", o.CompletedAtUtc is { } e ? Iso(e) : null),
                new XElement(ns + "MaterialProducedActual",
                    new XElement(ns + "MaterialDefinitionID", o.PartId.ToString("D")),
                    Quantity(ns, o.GoodQty, o.Unit, "GOOD"),
                    Quantity(ns, o.ScrapQty, o.Unit, "SCRAP"),
                    Quantity(ns, o.ReworkQty, o.Unit, "REWORK")));

            root.Add(new XElement(ns + "ProductionResponse",
                new XElement(ns + "ID", o.OrderNo),
                new XElement(ns + "ProductionRequestID", o.OrderNo),
                new XElement(ns + "ResponseState", o.Status.ToString()),
                segment));
        }

        return new XDocument(new XDeclaration("1.0", "utf-8", null), root).ToString(SaveOptions.None);
    }

    private static XElement Quantity(XNamespace ns, decimal value, string? unit, string key)
        => new(ns + "Quantity",
            new XElement(ns + "QuantityString", value.ToString(CultureInfo.InvariantCulture)),
            new XElement(ns + "DataType", "decimal"),
            string.IsNullOrWhiteSpace(unit) ? null : new XElement(ns + "UnitOfMeasure", unit),
            new XElement(ns + "Key", key));

    private static XElement? Child(XElement? parent, string localName)
        => parent?.Elements().FirstOrDefault(e => e.Name.LocalName == localName);

    private static string? Text(XElement? parent, string localName)
    {
        var value = Child(parent, localName)?.Value;
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private static DateTimeOffset? Time(XElement? parent, string localName)
        => DateTimeOffset.TryParse(Text(parent, localName), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t)
            ? t.ToUniversalTime()
            : null;

    private static string Iso(DateTimeOffset value) => value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
}
