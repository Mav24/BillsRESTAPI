BEGIN TRANSACTION;
CREATE TABLE [BillPaymentApprovalRequests] (
    [Id] nvarchar(450) NOT NULL,
    [BillId] int NOT NULL,
    [OwnerUserId] nvarchar(450) NOT NULL,
    [RequesterUserId] nvarchar(450) NOT NULL,
    [RequestedAt] datetime2 NOT NULL,
    [Approved] bit NOT NULL DEFAULT CAST(0 AS bit),
    [Rejected] bit NOT NULL DEFAULT CAST(0 AS bit),
    [RespondedAt] datetime2 NULL,
    CONSTRAINT [PK_BillPaymentApprovalRequests] PRIMARY KEY ([Id]),
    CONSTRAINT [FK_BillPaymentApprovalRequests_Bills_BillId] FOREIGN KEY ([BillId]) REFERENCES [Bills] ([Id]) ON DELETE CASCADE,
    CONSTRAINT [FK_BillPaymentApprovalRequests_Users_OwnerUserId] FOREIGN KEY ([OwnerUserId]) REFERENCES [Users] ([Id]),
    CONSTRAINT [FK_BillPaymentApprovalRequests_Users_RequesterUserId] FOREIGN KEY ([RequesterUserId]) REFERENCES [Users] ([Id])
);

CREATE INDEX [IX_BillPaymentApprovalRequests_BillId_RequesterUserId_Approved_Rejected] ON [BillPaymentApprovalRequests] ([BillId], [RequesterUserId], [Approved], [Rejected]);

CREATE INDEX [IX_BillPaymentApprovalRequests_OwnerUserId] ON [BillPaymentApprovalRequests] ([OwnerUserId]);

CREATE INDEX [IX_BillPaymentApprovalRequests_RequesterUserId] ON [BillPaymentApprovalRequests] ([RequesterUserId]);

INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
VALUES (N'20261219174055_AddBillPaymentApprovalRequests', N'10.0.1');

COMMIT;
GO

