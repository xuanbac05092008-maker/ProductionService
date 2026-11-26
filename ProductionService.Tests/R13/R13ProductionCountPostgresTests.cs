using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using ProductionService.Domain.Entities;
using ProductionService.Infrastructure.Persistence;
using ProductionService.Infrastructure.Repositories;
using Xunit;

namespace ProductionService.Tests.R13;

/// <summary>
/// R13 (hồi quy 24/9/2026) — lưu sản lượng từ Edge trên PostgreSQL thật với EnableRetryOnFailure như runtime.
/// Trước khi sửa, BeginTransaction ném "execution strategy does not support user-initiated transactions".
/// Chạy khi đặt biến môi trường QONE_TEST_PG (ví dụ "Host=localhost;Port=5432;Username=qone;Password=qone_dev");
/// test tạo và xóa một database tạm.
/// </summary>
public class R13ProductionCountPostgresTests
{
    [Fact]
    public async Task AddAsync_WorksWithRetryingStrategy_AndIsIdempotentPerMessage()
    {
        var baseCs = Environment.GetEnvironmentVariable("QONE_TEST_PG");
        if (string.IsNullOrWhiteSpace(baseCs)) return; // không có PostgreSQL thử nghiệm: bỏ qua

        var dbName = "qone_test_" + Guid.NewGuid().ToString("N")[..12];
        var options = new DbContextOptionsBuilder<NpgsqlProductionDbContext>()
            .UseNpgsql($"{baseCs};Database={dbName}", n => n.EnableRetryOnFailure()).Options;
        await using var db = new NpgsqlProductionDbContext(options);
        await db.Database.EnsureCreatedAsync();
        try
        {
            var repo = new ProductionCountRepository(db);
            var station = Guid.NewGuid();
            var bucket = new DateTimeOffset(2026, 9, 24, 8, 0, 0, TimeSpan.Zero);
            var m1 = Guid.NewGuid();

            (await repo.AddAsync(station, bucket, 2, 0, ProductionCountSource.Auto, null, m1)).Should().BeTrue();
            (await repo.AddAsync(station, bucket, 2, 0, ProductionCountSource.Auto, null, m1)).Should().BeFalse("bản tin trùng bị bỏ");
            (await repo.AddAsync(station, bucket, 3, 1, ProductionCountSource.Auto, null, Guid.NewGuid())).Should().BeTrue();

            var rows = await repo.QueryAsync(station, bucket, bucket.AddMinutes(1));
            rows.Should().ContainSingle();
            (rows[0].TotalQty, rows[0].RejectQty).Should().Be((5m, 1m));
        }
        finally
        {
            await db.Database.EnsureDeletedAsync();
        }
    }
}
