BEGIN TRANSACTION;
CREATE TABLE [BillShareInvitations] (
    [Id] TEXT NOT NULL,
    [BillId] INTEGER NOT NULL,
    [FromUserId] TEXT NOT NULL,
    [ToUserId] TEXT NOT NULL,
    [ToEmail] TEXT NOT NULL,
    [TokenHash] TEXT NOT NULL,
    [CreatedAt] TEXT NOT NULL,
    [ExpiresAt] TEXT NOT NULL,
    [Accepted] INTEGER NOT NULL DEFAULT CAST(0 AS INTEGER),
    [Declined] INTEGER NOT NULL DEFAULT CAST(0 AS INTEGER),
    [RespondedAt] TEXT NULL,
    CONSTRAINT [PK_BillShareInvitations] PRIMARY KEY ([Id]),
    CONSTRAINT [FK_BillShareInvitations_Bills_BillId] FOREIGN KEY ([BillId]) REFERENCES [Bills] ([Id]) ON DELETE CASCADE,
    CONSTRAINT [FK_BillShareInvitations_Users_FromUserId] FOREIGN KEY ([FromUserId]) REFERENCES [Users] ([Id]),
    CONSTRAINT [FK_BillShareInvitations_Users_ToUserId] FOREIGN KEY ([ToUserId]) REFERENCES [Users] ([Id])
);

CREATE INDEX [IX_BillShareInvitations_BillId_ToUserId_Accepted_Declined] ON [BillShareInvitations] ([BillId], [ToUserId], [Accepted], [Declined]);

CREATE INDEX [IX_BillShareInvitations_FromUserId] ON [BillShareInvitations] ([FromUserId]);

CREATE UNIQUE INDEX [IX_BillShareInvitations_TokenHash] ON [BillShareInvitations] ([TokenHash]);

CREATE INDEX [IX_BillShareInvitations_ToUserId] ON [BillShareInvitations] ([ToUserId]);

INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
VALUES (N'20261219163904_AddBillShareInvitations', N'10.0.1');

COMMIT;
GO

