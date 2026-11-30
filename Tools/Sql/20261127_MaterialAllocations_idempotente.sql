-- Migración 20261127062243_MaterialAllocations (reparto de material por práctica y periodo, 27/11/2026).
-- Script IDEMPOTENTE generado con «dotnet ef migrations script --idempotent»: se puede correr más de una vez.
-- Ya aplicado en EXP (respaldo previo EXP_PRE_REPARTO_20261127.bak). NO correr en REAL ni en la nube sin respaldo
-- y sin el pedido expreso de publicar; la migración anterior requerida es la última ya aplicada en esa base.

BEGIN TRANSACTION;
IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127062243_MaterialAllocations'
)
BEGIN
    CREATE TABLE [MaterialAllocations] (
        [Id] int NOT NULL IDENTITY,
        [PlanningId] int NOT NULL,
        [ArticleId] int NOT NULL,
        [ClassPeriodId] int NOT NULL,
        [Quantity] decimal(12,2) NOT NULL,
        [IsDeleted] bit NOT NULL,
        [DeletedDate] datetime2 NULL,
        [CreatedById] int NULL,
        [CreatedDate] datetime2 NOT NULL,
        [ModifiedById] int NULL,
        [LastModifiedDate] datetime2 NULL,
        CONSTRAINT [PK_MaterialAllocations] PRIMARY KEY ([Id]),
        CONSTRAINT [CK_MaterialAllocations_Quantity] CHECK ([Quantity] >= 0),
        CONSTRAINT [FK_MaterialAllocations_Articles_ArticleId] FOREIGN KEY ([ArticleId]) REFERENCES [Articles] ([Id]) ON DELETE NO ACTION,
        CONSTRAINT [FK_MaterialAllocations_ClassPeriods_ClassPeriodId] FOREIGN KEY ([ClassPeriodId]) REFERENCES [ClassPeriods] ([Id]) ON DELETE NO ACTION,
        CONSTRAINT [FK_MaterialAllocations_Plannings_PlanningId] FOREIGN KEY ([PlanningId]) REFERENCES [Plannings] ([Id]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127062243_MaterialAllocations'
)
BEGIN
    CREATE INDEX [IX_MaterialAllocations_ArticleId] ON [MaterialAllocations] ([ArticleId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127062243_MaterialAllocations'
)
BEGIN
    CREATE INDEX [IX_MaterialAllocations_ClassPeriodId] ON [MaterialAllocations] ([ClassPeriodId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127062243_MaterialAllocations'
)
BEGIN
    CREATE INDEX [IX_MaterialAllocations_PlanningId_ArticleId_IsDeleted] ON [MaterialAllocations] ([PlanningId], [ArticleId], [IsDeleted]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127062243_MaterialAllocations'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261127062243_MaterialAllocations', N'9.0.19');
END;

COMMIT;
GO

