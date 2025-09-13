using System;
using System.Data.SqlClient;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using EcwidSync.Infrastructure.Ef;

namespace EcwidSync.Infrastructure.Stores;

public static class SupplierEnsureTables
{
    private static readonly SemaphoreSlim _gate = new(1, 1);
    private static volatile bool _initialized;

    public static async Task EnsureAsync(EcwidDbContext db, CancellationToken ct)
    {
        if (_initialized) return;
        await _gate.WaitAsync(ct);
        try
        {
            if (_initialized) return;

            await EnsureDatabaseExistsAsync(db, ct);

            // ----------------------------- Suppliers -----------------------------
            await ExecIgnoreExistsAsync(db, @"
IF OBJECT_ID('dbo.Suppliers','U') IS NULL
BEGIN
    CREATE TABLE dbo.Suppliers(
        SupplierId INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
        [Key] NVARCHAR(32) NOT NULL UNIQUE,
        [Name] NVARCHAR(128) NOT NULL
    );
END", ct);

            // --------------------------- SupplierItems ---------------------------
            await ExecIgnoreExistsAsync(db, @"
IF OBJECT_ID('dbo.SupplierItems','U') IS NULL
BEGIN
    CREATE TABLE dbo.SupplierItems(
        SupplierItemId BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY,
        SupplierId     INT NOT NULL,
        SupplierCode   NVARCHAR(128) NOT NULL,
        ManufacturerPartNo NVARCHAR(128) NULL,
        Brand          NVARCHAR(128) NULL,
        [Name]         NVARCHAR(1024) NOT NULL,
        Category       NVARCHAR(256) NULL,
        Subcategory    NVARCHAR(256) NULL,
        Ean            NVARCHAR(32)  NULL,
        Price          DECIMAL(18,2) NULL,
        Stock1         INT NULL,
        Stock2         INT NULL,
        WeightKg       DECIMAL(18,3) NULL,
        ImportedAt     DATETIME2 NOT NULL,
        RawJson        NVARCHAR(MAX) NOT NULL,
        CONSTRAINT UQ_SupplierItems UNIQUE (SupplierId, SupplierCode),
        CONSTRAINT FK_SupplierItems_Suppliers FOREIGN KEY (SupplierId)
            REFERENCES dbo.Suppliers(SupplierId) ON DELETE CASCADE
    );
END

IF COL_LENGTH('dbo.SupplierItems','CategoryPath') IS NULL
    ALTER TABLE dbo.SupplierItems ADD CategoryPath NVARCHAR(500) NULL;

IF COL_LENGTH('dbo.SupplierItems','SupplierCategoryId') IS NULL
    ALTER TABLE dbo.SupplierItems ADD SupplierCategoryId INT NULL;

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name='IX_SupplierItems_SupplierId' AND object_id=OBJECT_ID('dbo.SupplierItems'))
    CREATE INDEX IX_SupplierItems_SupplierId ON dbo.SupplierItems(SupplierId);

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name='IX_SupplierItems_SupplierCategoryId' AND object_id=OBJECT_ID('dbo.SupplierItems'))
    CREATE INDEX IX_SupplierItems_SupplierCategoryId ON dbo.SupplierItems(SupplierCategoryId);

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name='IX_SupplierItems_CategoryPath' AND object_id=OBJECT_ID('dbo.SupplierItems'))
    CREATE INDEX IX_SupplierItems_CategoryPath ON dbo.SupplierItems(CategoryPath);
", ct);

            // ------------------------ SupplierCategories ------------------------
            await ExecIgnoreExistsAsync(db, @"
IF OBJECT_ID('dbo.SupplierCategories','U') IS NULL
BEGIN
    CREATE TABLE dbo.SupplierCategories(
        SupplierCategoryId INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
        SupplierId INT NOT NULL,
        ParentSupplierCategoryId INT NULL,
        [Name] NVARCHAR(200) NOT NULL,
        FullPath NVARCHAR(500) NOT NULL,
        UpdatedAt DATETIME2 NOT NULL CONSTRAINT DF_SupplierCategories_UpdatedAt DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_SupplierCategories_Supplier FOREIGN KEY (SupplierId)
            REFERENCES dbo.Suppliers(SupplierId) ON DELETE CASCADE,
        CONSTRAINT FK_SupplierCategories_Parent FOREIGN KEY (ParentSupplierCategoryId)
            REFERENCES dbo.SupplierCategories(SupplierCategoryId)
    );
END

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name='UX_SupplierCategories_Supplier_FullPath' AND object_id=OBJECT_ID('dbo.SupplierCategories'))
    CREATE UNIQUE INDEX UX_SupplierCategories_Supplier_FullPath ON dbo.SupplierCategories(SupplierId, FullPath);

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name='IX_SupplierCategories_SupplierId' AND object_id=OBJECT_ID('dbo.SupplierCategories'))
    CREATE INDEX IX_SupplierCategories_SupplierId ON dbo.SupplierCategories(SupplierId);

IF NOT EXISTS (SELECT 1 FROM sys.indexes 
               WHERE name='UX_SupplierCategories_Supplier_SupplierCategoryId' 
                 AND object_id=OBJECT_ID('dbo.SupplierCategories'))
    CREATE UNIQUE INDEX UX_SupplierCategories_Supplier_SupplierCategoryId
        ON dbo.SupplierCategories(SupplierId, SupplierCategoryId);
", ct);

            // ------- FK composta SupplierItems → SupplierCategories -------------
            await ExecIgnoreExistsAsync(db, @"
IF EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name='FK_SupplierItems_SupplierCategories')
    ALTER TABLE dbo.SupplierItems DROP CONSTRAINT FK_SupplierItems_SupplierCategories;

IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name='FK_SupplierItems_SupplierCategories_Composite')
BEGIN
    ALTER TABLE dbo.SupplierItems
    ADD CONSTRAINT FK_SupplierItems_SupplierCategories_Composite
        FOREIGN KEY (SupplierId, SupplierCategoryId)
        REFERENCES dbo.SupplierCategories(SupplierId, SupplierCategoryId);
END
", ct);

            // ------------------------- CategoryMappings --------------------------
            await ExecIgnoreExistsAsync(db, @"
IF OBJECT_ID('dbo.CategoryMappings','U') IS NULL
BEGIN
    CREATE TABLE dbo.CategoryMappings(
        SupplierId INT NOT NULL,
        SupplierCategoryId INT NOT NULL,
        EcwidCategoryId INT NOT NULL,
        Notes NVARCHAR(400) NULL,
        Confidence DECIMAL(4,3) NULL,
        UpdatedAt DATETIME2 NOT NULL 
            CONSTRAINT DF_CategoryMappings_UpdatedAt DEFAULT SYSUTCDATETIME(),
        CONSTRAINT PK_CategoryMappings PRIMARY KEY (SupplierId, SupplierCategoryId)
    );
END

IF EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name='FK_CategoryMappings_Supplier')
    ALTER TABLE dbo.CategoryMappings DROP CONSTRAINT FK_CategoryMappings_Supplier;
IF EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name='FK_CategoryMappings_SupplierCategory')
    ALTER TABLE dbo.CategoryMappings DROP CONSTRAINT FK_CategoryMappings_SupplierCategory;
IF EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name='FK_CategoryMappings_SupplierCategory_Composite')
    ALTER TABLE dbo.CategoryMappings DROP CONSTRAINT FK_CategoryMappings_SupplierCategory_Composite;

ALTER TABLE dbo.CategoryMappings
    ADD CONSTRAINT FK_CategoryMappings_SupplierCategory_Composite
        FOREIGN KEY (SupplierId, SupplierCategoryId)
        REFERENCES dbo.SupplierCategories(SupplierId, SupplierCategoryId)
        ON DELETE CASCADE;

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name='IX_CategoryMappings_EcwidCategoryId' 
               AND object_id=OBJECT_ID('dbo.CategoryMappings'))
    CREATE INDEX IX_CategoryMappings_EcwidCategoryId ON dbo.CategoryMappings(EcwidCategoryId);
", ct);

            // ----------------------------- Categories (Ecwid) -----------------------------
            await ExecIgnoreExistsAsync(db, @"
IF OBJECT_ID('dbo.Categories','U') IS NULL
BEGIN
    CREATE TABLE dbo.Categories(
        CategoryId   INT NOT NULL PRIMARY KEY,   -- ID do Ecwid
        ParentId     INT NULL,
        [Name]       NVARCHAR(256) NOT NULL,
        [Enabled]    BIT NOT NULL CONSTRAINT DF_Categories_Enabled DEFAULT(1),
        ProductCount INT NOT NULL CONSTRAINT DF_Categories_ProductCount DEFAULT(0),
        [Updated]    DATETIME2 NULL,
        RawJson      NVARCHAR(MAX) NOT NULL CONSTRAINT DF_Categories_RawJson DEFAULT(N'{}'),
        CONSTRAINT FK_Categories_Parent FOREIGN KEY (ParentId) REFERENCES dbo.Categories(CategoryId)
    );
END


IF COL_LENGTH('dbo.Categories','RawJson') IS NULL
BEGIN
    ALTER TABLE dbo.Categories
        ADD RawJson NVARCHAR(MAX) NOT NULL
            CONSTRAINT DF_Categories_RawJson DEFAULT(N'{}') WITH VALUES;
END

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name='IX_Categories_ParentId' AND object_id=OBJECT_ID('dbo.Categories'))
    CREATE INDEX IX_Categories_ParentId ON dbo.Categories(ParentId);
", ct);


            // ------------------------------- Products (Ecwid) ------------------------------
            await ExecIgnoreExistsAsync(db, @"
IF OBJECT_ID('dbo.Products','U') IS NULL
BEGIN
    CREATE TABLE dbo.Products(
        ProductId INT NOT NULL PRIMARY KEY,           -- ID do Ecwid
        Sku       NVARCHAR(64) NULL,
        [Name]    NVARCHAR(1024) NOT NULL,
        -- colunas esperadas pelo import
        CompareToPrice   DECIMAL(18,2) NULL,
        Price            DECIMAL(18,2) NULL,
        Quantity         INT NULL,
        TrackInventory   BIT NOT NULL CONSTRAINT DF_Products_TrackInventory DEFAULT(0),
        RawJson          NVARCHAR(MAX) NOT NULL CONSTRAINT DF_Products_RawJson DEFAULT(N'{}'),
        -- já existentes
        [Enabled] BIT NOT NULL CONSTRAINT DF_Products_Enabled DEFAULT(1),
        [Updated] DATETIME2 NOT NULL
    );
END

-- Acrescentar colunas em falta (idempotente)
IF COL_LENGTH('dbo.Products','CompareToPrice') IS NULL
    ALTER TABLE dbo.Products ADD CompareToPrice DECIMAL(18,2) NULL;

IF COL_LENGTH('dbo.Products','Price') IS NULL
    ALTER TABLE dbo.Products ADD Price DECIMAL(18,2) NULL;

IF COL_LENGTH('dbo.Products','Quantity') IS NULL
    ALTER TABLE dbo.Products ADD Quantity INT NULL;

IF COL_LENGTH('dbo.Products','TrackInventory') IS NULL
BEGIN
    ALTER TABLE dbo.Products ADD TrackInventory BIT NOT NULL CONSTRAINT DF_Products_TrackInventory DEFAULT(0);
    -- garantir valores existentes inicializados
    UPDATE dbo.Products SET TrackInventory = 0 WHERE TrackInventory IS NULL;
END

IF COL_LENGTH('dbo.Products','RawJson') IS NULL
BEGIN
    ALTER TABLE dbo.Products ADD RawJson NVARCHAR(MAX) NOT NULL CONSTRAINT DF_Products_RawJson DEFAULT(N'{}');
    -- valores existentes
    UPDATE dbo.Products SET RawJson = N'{}' WHERE RawJson IS NULL;
END

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name='IX_Products_Enabled' AND object_id=OBJECT_ID('dbo.Products'))
    CREATE INDEX IX_Products_Enabled ON dbo.Products([Enabled]);

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name='IX_Products_Updated' AND object_id=OBJECT_ID('dbo.Products'))
    CREATE INDEX IX_Products_Updated ON dbo.Products([Updated]);
", ct);


            // -------------------------- ProductCategories (Ecwid) ----------------
            await ExecIgnoreExistsAsync(db, @"
IF OBJECT_ID('dbo.ProductCategories','U') IS NULL
BEGIN
    CREATE TABLE dbo.ProductCategories(
        ProductId  INT NOT NULL,
        CategoryId INT NOT NULL,
        CONSTRAINT PK_ProductCategories PRIMARY KEY (ProductId, CategoryId),
        CONSTRAINT FK_ProductCategories_Product  FOREIGN KEY (ProductId)  REFERENCES dbo.Products(ProductId)   ON DELETE CASCADE,
        CONSTRAINT FK_ProductCategories_Category FOREIGN KEY (CategoryId) REFERENCES dbo.Categories(CategoryId) ON DELETE CASCADE
    );
END

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name='IX_ProductCategories_CategoryId' AND object_id=OBJECT_ID('dbo.ProductCategories'))
    CREATE INDEX IX_ProductCategories_CategoryId ON dbo.ProductCategories(CategoryId);
", ct);

            _initialized = true;
        }
        finally { _gate.Release(); }
    }

    private static async Task EnsureDatabaseExistsAsync(EcwidDbContext db, CancellationToken ct)
    {
        var cs = db.Database.GetDbConnection().ConnectionString;
        var sb = new SqlConnectionStringBuilder(cs);
        if (string.IsNullOrWhiteSpace(sb.InitialCatalog))
            throw new InvalidOperationException("ConnectionString sem Initial Catalog/Database.");

        var sbMaster = new SqlConnectionStringBuilder(cs) { InitialCatalog = "master" };
        await using var conn = new SqlConnection(sbMaster.ConnectionString);
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "IF DB_ID(@db) IS NULL EXEC('CREATE DATABASE [' + @db + ']')";
        cmd.Parameters.AddWithValue("@db", sb.InitialCatalog);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task ExecIgnoreExistsAsync(EcwidDbContext db, string sql, CancellationToken ct)
    {
        // Evita que EF/ExecuteSqlRaw tente fazer string.Format em chavetas do SQL
        // (ex.: N'{}' -> N'{{}}')
        var safeSql = sql.Replace("{", "{{").Replace("}", "}}");

        try
        {
            // Usa o overload que NÃO faz formatação de parâmetros
            await db.Database.ExecuteSqlRawAsync(safeSql, Array.Empty<object>(), ct);
        }
        catch (SqlException ex) when (ex.Number == 2714 || ex.Message.Contains("already an object named"))
        {
            // corrida: outra chamada criou no intervalo – é seguro ignorar
        }
    }
}
