-- Chạy trên DB đã từng áp dụng AddEquipmentAssetsAndMaintenance của service gage cũ,
-- trước khi bật PRODUCTION_DB_MIGRATE. DB mới không chạy script này.

-- PostgreSQL:
INSERT INTO "__ef_migrations" ("MigrationId", "ProductVersion")
SELECT '20260920064341_MoveMaintenanceToProduction', '8.0.10'
WHERE EXISTS (SELECT 1 FROM information_schema.tables WHERE table_name = 'maintenance_orders')
  AND NOT EXISTS (SELECT 1 FROM "__ef_migrations" WHERE "MigrationId" = '20260920064341_MoveMaintenanceToProduction');

-- SQL Server (chạy riêng khối dưới, không chạy cùng khối PostgreSQL):
-- IF OBJECT_ID(N'[maintenance_orders]', N'U') IS NOT NULL
--    AND NOT EXISTS (SELECT 1 FROM [__ef_migrations] WHERE [MigrationId] = N'20260920064337_MoveMaintenanceToProduction')
-- INSERT INTO [__ef_migrations] ([MigrationId], [ProductVersion])
-- VALUES (N'20260920064337_MoveMaintenanceToProduction', N'8.0.10');
