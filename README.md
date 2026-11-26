# ProductionService — MRP, Lịch trình & Work Order (Q-One MES)

Service hoạch định & kiểm soát sản xuất theo thiết kế `docs/tu-van-manufacturing-management-qone-mes.md` §3.1 và `docs/chuan-hoa-service-manufacturing-management-qone-mes.md`.

- Port dev: **5010** · Route gateway: `/productionservice/*` · DB: SQL Server (schema `production`), cấu hình qua Config-Center (section `ProductionService`).
- Aggregate: `ProductionOrder` (Planned→Released→Dispatched→InProgress→Completed→Closed), `MrpRun` + `PlannedOrderSuggestion`, `ScheduleSlot`.
- Phụ thuộc service khác (cấu hình `ConfigService:BaseUrl`, `InventoryService:BaseUrl`):
  - BOM active: `ConfigService` `GET api/boms/active-by-part/{partId}`
  - Tồn khả dụng: `InventoryService` `GET api/stock/level?partId=`
- MRP v1: nổ BOM một cấp, tính scrap%; đề xuất Make/Purchase; duyệt Make → tạo Work Order.

## Build / test / migration
```powershell
dotnet build ProductionService/ProductionService.sln
dotnet test  ProductionService/ProductionService.Tests/ProductionService.Tests.csproj
dotnet ef migrations add InitialProduction --project ProductionService.Infrastructure --startup-project ProductionService.Api --context ProductionDbContext --output-dir Persistence/Migrations
```
Migration khi chạy là opt-in qua env `PRODUCTION_DB_MIGRATE=true`.

## Thêm bảng mới vào DB qua EF Core Migrations

EF tooling đã được cấu hình để chạy mà **không cần** ConfigCenter hay DB thật lúc design-time:
`ProductionService.Infrastructure/Persistence/ProductionDbContextFactory.cs` implement
`IDesignTimeDbContextFactory<ProductionDbContext>` + history table `__ef_migrations`. Vì có factory
này, `dotnet ef` dùng thẳng nó và **bỏ qua** `Program.cs` (nếu không có factory, EF sẽ dựng app thật
và treo ở `ConfigCenterBootstrap.ApplyAsync`).

Provider được chọn qua env `PRODUCTION_DESIGN_PROVIDER`, **mặc định `Npgsql`** để khớp deployment
PostgreSQL thật của Q-OneMES (đồng bộ logic chọn provider của `DependencyInjection` ở runtime).
Đặt `PRODUCTION_DESIGN_PROVIDER=SqlServer` nếu cần sinh migration cho SQL Server. **Lưu ý:** migration
sinh ra phụ thuộc provider (Postgres: `uuid`/`text`/`timestamptz`/`numeric`; SqlServer:
`uniqueidentifier`/`nvarchar`/`datetimeoffset`/`decimal`) — không dùng lẫn giữa 2 provider.

> Mọi lệnh `dotnet ef` chạy từ thư mục `ProductionService/`. Cần công cụ EF:
> `dotnet tool install --global dotnet-ef` (một lần cho máy).

### Quy trình thêm 1 bảng mới (lặp lại được)

1. **Thêm/sửa entity** trong `ProductionService.Infrastructure/Persistence/Entities/`
   (ví dụ tạo `MyNewThingEntity.cs`, đánh `[Table("my_new_things")]` + `[Column(...)]`,
   đặt `[Key]` cho khóa chính — theo mẫu `ProductionEntities.cs`).

2. **Khai báo `DbSet` + cấu hình** trong
   `ProductionService.Infrastructure/Persistence/ProductionDbContext.cs`:
   ```csharp
   public DbSet<MyNewThingEntity> MyNewThings => Set<MyNewThingEntity>();

   // trong OnModelCreating(...)
   modelBuilder.Entity<MyNewThingEntity>(entity =>
   {
       entity.HasIndex(x => x.Code).IsUnique();
       // .HasOne(...).WithMany(...).HasForeignKey(...) nếu có quan hệ
   });
   ```
   Schema mặc định là `production` (đặt ở `ProductionDbContext.DefaultSchema`).

3. **Sinh migration** (đặt vào `Persistence/Migrations`, KHÔNG đụng DB):
   ```powershell
   cd ProductionService
   dotnet ef migrations add AddMyNewThing --project ProductionService.Infrastructure --startup-project ProductionService.Api --context ProductionDbContext --output-dir Persistence/Migrations
   ```
   Nếu cần trỏ tới PostgreSQL khác lúc design-time (thường không cần cho `migrations add`):
   ```powershell
   $env:PRODUCTION_DESIGN_CONNSTR = "Host=localhost;Port=5432;Database=nmi_historian;Username=nmi;Password=nmi_secret"
   ```

4. **Áp dụng vào DB**, chọn 1 trong 2:
   - Chạy tay (khuyến nghị khi phát triển):
     ```powershell
     dotnet ef database update --project ProductionService.Infrastructure --startup-project ProductionService.Api --context ProductionDbContext
     ```
   - Hoặc auto khi khởi động service: đặt env `PRODUCTION_DB_MIGRATE=true`
     (cơ chế `db.Database.Migrate()` đã có sẵn trong `ProductionService.Api/Program.cs`).

Gỡ migration cuối chưa apply: `dotnet ef migrations remove --project ProductionService.Infrastructure --startup-project ProductionService.Api --context ProductionDbContext`.
