BEGIN TRANSACTION;
IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219112707_ReceptionDailyCheckoutReview'
)
BEGIN
    CREATE TABLE [ReceptionDayReviews] (
        [Id] int NOT NULL IDENTITY,
        [ClinicDate] date NOT NULL,
        [ReviewedAt] datetime2 NOT NULL,
        [ReviewedBy] nvarchar(450) NOT NULL,
        [CreatedAt] datetime2 NOT NULL,
        [CreatedBy] nvarchar(max) NULL,
        [UpdatedAt] datetime2 NULL,
        [UpdatedBy] nvarchar(max) NULL,
        [IsDeleted] bit NOT NULL,
        [DeletedAt] datetime2 NULL,
        [DeletedBy] nvarchar(max) NULL,
        CONSTRAINT [PK_ReceptionDayReviews] PRIMARY KEY ([Id])
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219112707_ReceptionDailyCheckoutReview'
)
BEGIN
    CREATE UNIQUE INDEX [IX_ReceptionDayReviews_ClinicDate] ON [ReceptionDayReviews] ([ClinicDate]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261219112707_ReceptionDailyCheckoutReview'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261219112707_ReceptionDailyCheckoutReview', N'10.0.2');
END;

COMMIT;
GO

