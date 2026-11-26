using System;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace ProductionService.Infrastructure.Persistence;

/// <summary>
/// Lớp con theo provider: mỗi provider có bộ migration riêng
/// (<c>Persistence/Migrations/SqlServer</c>, <c>Persistence/Migrations/Npgsql</c>).
/// Runtime đăng ký <see cref="ProductionDbContext"/> trỏ tới lớp con tương ứng theo <c>Database:Provider</c>.
/// Bảng lịch sử migration: <c>__ef_migrations</c>.
/// </summary>
public sealed class SqlServerProductionDbContext : ProductionDbContext
{
    public SqlServerProductionDbContext(DbContextOptions<SqlServerProductionDbContext> options) : base(options) { }
}

public sealed class NpgsqlProductionDbContext : ProductionDbContext
{
    public NpgsqlProductionDbContext(DbContextOptions<NpgsqlProductionDbContext> options) : base(options) { }
}

/// <summary>
/// Design-time factory cho EF tooling — KHÔNG phụ thuộc ConfigCenter/appsettings.
/// Chuỗi kết nối override bằng env <c>PRODUCTION_DESIGN_CONNSTR</c> (migrations add không cần DB thật).
/// </summary>
public sealed class SqlServerProductionDbContextFactory : IDesignTimeDbContextFactory<SqlServerProductionDbContext>
{
    public SqlServerProductionDbContext CreateDbContext(string[] args)
    {
        var cs = Environment.GetEnvironmentVariable("PRODUCTION_DESIGN_CONNSTR")
                 ?? "Server=localhost;Database=spc;Trusted_Connection=True;TrustServerCertificate=True";
        return new SqlServerProductionDbContext(
            new DbContextOptionsBuilder<SqlServerProductionDbContext>().UseSqlServer(cs, b => b.MigrationsHistoryTable("__ef_migrations")).Options);
    }
}

public sealed class NpgsqlProductionDbContextFactory : IDesignTimeDbContextFactory<NpgsqlProductionDbContext>
{
    public NpgsqlProductionDbContext CreateDbContext(string[] args)
    {
        var cs = Environment.GetEnvironmentVariable("PRODUCTION_DESIGN_CONNSTR")
                 ?? "Host=localhost;Port=5432;Database=spc;Username=postgres;Password=postgres";
        return new NpgsqlProductionDbContext(
            new DbContextOptionsBuilder<NpgsqlProductionDbContext>().UseNpgsql(cs, b => b.MigrationsHistoryTable("__ef_migrations")).Options);
    }
}
