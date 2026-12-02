BEGIN TRANSACTION;
CREATE TABLE [InboxNotifications] (
    [Id] bigint NOT NULL IDENTITY,
    [RecipientId] nvarchar(450) NOT NULL,
    [Audience] nvarchar(24) NOT NULL,
    [SourceKey] nvarchar(96) NOT NULL,
    [Kind] nvarchar(32) NOT NULL,
    [ResourceId] int NOT NULL,
    [ItemCount] int NOT NULL,
    [Amount] decimal(18,2) NULL,
    [CreatedAt] datetime2 NOT NULL,
    [ReadAt] datetime2 NULL,
    [DeliverAfter] datetime2 NULL,
    [DeliveryAttempts] int NOT NULL,
    [DeliveryVersion] int NOT NULL,
    CONSTRAINT [PK_InboxNotifications] PRIMARY KEY ([Id])
);

CREATE INDEX [IX_InboxNotifications_DeliverAfter_Id] ON [InboxNotifications] ([DeliverAfter], [Id]) WHERE [DeliverAfter] IS NOT NULL;

CREATE INDEX [IX_InboxNotifications_RecipientId_Id] ON [InboxNotifications] ([RecipientId], [Id] DESC);

CREATE INDEX [IX_InboxNotifications_RecipientId_ReadAt_Id] ON [InboxNotifications] ([RecipientId], [ReadAt], [Id]);

CREATE UNIQUE INDEX [IX_InboxNotifications_SourceKey_RecipientId] ON [InboxNotifications] ([SourceKey], [RecipientId]);

INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
VALUES (N'20261128160140_EmployeeNotificationInbox', N'10.0.2');

COMMIT;
GO

