-- PantryGo database schema for SQL Server (idempotent: safe to run more than once; it applies only missing migrations).
-- Use it only when the site's database user cannot apply migrations itself (PantryGo:AutoMigrate = false).
-- Run it in the target database (not master). Regenerate after a schema change with:
--   dotnet ef migrations script --idempotent --project src/PantryGo.Web --output deploy/sql/PantryGo-schema.sql
-- and keep this header (filtered indexes require QUOTED_IDENTIFIER ON; sqlcmd defaults to OFF unless run with -I).
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID(N'[__EFMigrationsHistory]') IS NULL
BEGIN
    CREATE TABLE [__EFMigrationsHistory] (
        [MigrationId] nvarchar(150) NOT NULL,
        [ProductVersion] nvarchar(32) NOT NULL,
        CONSTRAINT [PK___EFMigrationsHistory] PRIMARY KEY ([MigrationId])
    );
END;
GO

BEGIN TRANSACTION;
IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206114416_InitialSqlServer'
)
BEGIN
    CREATE TABLE [AspNetRoles] (
        [Id] nvarchar(450) NOT NULL,
        [Name] nvarchar(256) NULL,
        [NormalizedName] nvarchar(256) NULL,
        [ConcurrencyStamp] nvarchar(max) NULL,
        CONSTRAINT [PK_AspNetRoles] PRIMARY KEY ([Id])
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206114416_InitialSqlServer'
)
BEGIN
    CREATE TABLE [AspNetUsers] (
        [Id] nvarchar(450) NOT NULL,
        [DisplayName] nvarchar(max) NULL,
        [MustChangePassword] bit NOT NULL,
        [CreatedAtUtc] datetime2 NOT NULL,
        [UserName] nvarchar(256) NULL,
        [NormalizedUserName] nvarchar(256) NULL,
        [Email] nvarchar(256) NULL,
        [NormalizedEmail] nvarchar(256) NULL,
        [EmailConfirmed] bit NOT NULL,
        [PasswordHash] nvarchar(max) NULL,
        [SecurityStamp] nvarchar(max) NULL,
        [ConcurrencyStamp] nvarchar(max) NULL,
        [PhoneNumber] nvarchar(max) NULL,
        [PhoneNumberConfirmed] bit NOT NULL,
        [TwoFactorEnabled] bit NOT NULL,
        [LockoutEnd] datetimeoffset NULL,
        [LockoutEnabled] bit NOT NULL,
        [AccessFailedCount] int NOT NULL,
        CONSTRAINT [PK_AspNetUsers] PRIMARY KEY ([Id])
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206114416_InitialSqlServer'
)
BEGIN
    CREATE TABLE [Buildings] (
        [Id] int NOT NULL IDENTITY,
        [Name] nvarchar(850) COLLATE Latin1_General_100_CI_AS NOT NULL,
        [IsActive] bit NOT NULL,
        [CreatedAtUtc] datetime2 NOT NULL,
        [CreatedBy] nvarchar(256) NULL,
        [ModifiedAtUtc] datetime2 NULL,
        [ModifiedBy] nvarchar(256) NULL,
        CONSTRAINT [PK_Buildings] PRIMARY KEY ([Id])
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206114416_InitialSqlServer'
)
BEGIN
    CREATE TABLE [DataProtectionKeys] (
        [Id] int NOT NULL IDENTITY,
        [FriendlyName] nvarchar(max) NULL,
        [Xml] nvarchar(max) NULL,
        CONSTRAINT [PK_DataProtectionKeys] PRIMARY KEY ([Id])
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206114416_InitialSqlServer'
)
BEGIN
    CREATE TABLE [MenuCategories] (
        [Id] int NOT NULL IDENTITY,
        [Name] nvarchar(850) COLLATE Latin1_General_100_CI_AS NOT NULL,
        [IsActive] bit NOT NULL,
        [CreatedAtUtc] datetime2 NOT NULL,
        [CreatedBy] nvarchar(256) NULL,
        [ModifiedAtUtc] datetime2 NULL,
        [ModifiedBy] nvarchar(256) NULL,
        CONSTRAINT [PK_MenuCategories] PRIMARY KEY ([Id])
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206114416_InitialSqlServer'
)
BEGIN
    CREATE TABLE [ModifierGroups] (
        [Id] int NOT NULL IDENTITY,
        [Name] nvarchar(850) COLLATE Latin1_General_100_CI_AS NOT NULL,
        [IsRequired] bit NOT NULL,
        [SelectionType] int NOT NULL,
        [Description] nvarchar(100) NULL,
        [IsActive] bit NOT NULL,
        [CreatedAtUtc] datetime2 NOT NULL,
        [CreatedBy] nvarchar(256) NULL,
        [ModifiedAtUtc] datetime2 NULL,
        [ModifiedBy] nvarchar(256) NULL,
        CONSTRAINT [PK_ModifierGroups] PRIMARY KEY ([Id])
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206114416_InitialSqlServer'
)
BEGIN
    CREATE TABLE [Orders] (
        [Id] int NOT NULL IDENTITY,
        [PublicToken] nvarchar(64) NOT NULL,
        [OrderDateUtc] datetime2 NOT NULL,
        [Status] int NOT NULL,
        [Building] nvarchar(850) COLLATE Latin1_General_100_CI_AS NULL,
        [BuildingId] int NULL,
        [Floor] nvarchar(850) COLLATE Latin1_General_100_CI_AS NULL,
        [FloorId] int NULL,
        [Pantry] nvarchar(850) COLLATE Latin1_General_100_CI_AS NULL,
        [PantryId] int NULL,
        [Room] nvarchar(850) COLLATE Latin1_General_100_CI_AS NULL,
        [RoomId] int NULL,
        [Seat] nvarchar(100) COLLATE Latin1_General_100_CI_AS NULL,
        [LocationType] nvarchar(100) COLLATE Latin1_General_100_CI_AS NULL,
        [LocationTypeId] int NULL,
        [StatusChangedAtUtc] datetime2 NULL,
        [StatusChangedBy] nvarchar(256) NULL,
        [CancelledByCustomer] bit NOT NULL,
        CONSTRAINT [PK_Orders] PRIMARY KEY ([Id])
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206114416_InitialSqlServer'
)
BEGIN
    CREATE TABLE [AspNetRoleClaims] (
        [Id] int NOT NULL IDENTITY,
        [RoleId] nvarchar(450) NOT NULL,
        [ClaimType] nvarchar(max) NULL,
        [ClaimValue] nvarchar(max) NULL,
        CONSTRAINT [PK_AspNetRoleClaims] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_AspNetRoleClaims_AspNetRoles_RoleId] FOREIGN KEY ([RoleId]) REFERENCES [AspNetRoles] ([Id]) ON DELETE CASCADE
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206114416_InitialSqlServer'
)
BEGIN
    CREATE TABLE [AspNetUserClaims] (
        [Id] int NOT NULL IDENTITY,
        [UserId] nvarchar(450) NOT NULL,
        [ClaimType] nvarchar(max) NULL,
        [ClaimValue] nvarchar(max) NULL,
        CONSTRAINT [PK_AspNetUserClaims] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_AspNetUserClaims_AspNetUsers_UserId] FOREIGN KEY ([UserId]) REFERENCES [AspNetUsers] ([Id]) ON DELETE CASCADE
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206114416_InitialSqlServer'
)
BEGIN
    CREATE TABLE [AspNetUserLogins] (
        [LoginProvider] nvarchar(450) NOT NULL,
        [ProviderKey] nvarchar(450) NOT NULL,
        [ProviderDisplayName] nvarchar(max) NULL,
        [UserId] nvarchar(450) NOT NULL,
        CONSTRAINT [PK_AspNetUserLogins] PRIMARY KEY ([LoginProvider], [ProviderKey]),
        CONSTRAINT [FK_AspNetUserLogins_AspNetUsers_UserId] FOREIGN KEY ([UserId]) REFERENCES [AspNetUsers] ([Id]) ON DELETE CASCADE
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206114416_InitialSqlServer'
)
BEGIN
    CREATE TABLE [AspNetUserRoles] (
        [UserId] nvarchar(450) NOT NULL,
        [RoleId] nvarchar(450) NOT NULL,
        CONSTRAINT [PK_AspNetUserRoles] PRIMARY KEY ([UserId], [RoleId]),
        CONSTRAINT [FK_AspNetUserRoles_AspNetRoles_RoleId] FOREIGN KEY ([RoleId]) REFERENCES [AspNetRoles] ([Id]) ON DELETE CASCADE,
        CONSTRAINT [FK_AspNetUserRoles_AspNetUsers_UserId] FOREIGN KEY ([UserId]) REFERENCES [AspNetUsers] ([Id]) ON DELETE CASCADE
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206114416_InitialSqlServer'
)
BEGIN
    CREATE TABLE [AspNetUserTokens] (
        [UserId] nvarchar(450) NOT NULL,
        [LoginProvider] nvarchar(450) NOT NULL,
        [Name] nvarchar(450) NOT NULL,
        [Value] nvarchar(max) NULL,
        CONSTRAINT [PK_AspNetUserTokens] PRIMARY KEY ([UserId], [LoginProvider], [Name]),
        CONSTRAINT [FK_AspNetUserTokens_AspNetUsers_UserId] FOREIGN KEY ([UserId]) REFERENCES [AspNetUsers] ([Id]) ON DELETE CASCADE
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206114416_InitialSqlServer'
)
BEGIN
    CREATE TABLE [Floors] (
        [Id] int NOT NULL IDENTITY,
        [Name] nvarchar(850) COLLATE Latin1_General_100_CI_AS NOT NULL,
        [BuildingId] int NOT NULL,
        [IsActive] bit NOT NULL,
        [CreatedAtUtc] datetime2 NOT NULL,
        [CreatedBy] nvarchar(256) NULL,
        [ModifiedAtUtc] datetime2 NULL,
        [ModifiedBy] nvarchar(256) NULL,
        CONSTRAINT [PK_Floors] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_Floors_Buildings_BuildingId] FOREIGN KEY ([BuildingId]) REFERENCES [Buildings] ([Id]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206114416_InitialSqlServer'
)
BEGIN
    CREATE TABLE [MenuItems] (
        [Id] int NOT NULL IDENTITY,
        [Name] nvarchar(850) COLLATE Latin1_General_100_CI_AS NOT NULL,
        [MenuCategoryId] int NOT NULL,
        [Description] nvarchar(100) NULL,
        [IsActive] bit NOT NULL,
        [CreatedAtUtc] datetime2 NOT NULL,
        [CreatedBy] nvarchar(256) NULL,
        [ModifiedAtUtc] datetime2 NULL,
        [ModifiedBy] nvarchar(256) NULL,
        CONSTRAINT [PK_MenuItems] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_MenuItems_MenuCategories_MenuCategoryId] FOREIGN KEY ([MenuCategoryId]) REFERENCES [MenuCategories] ([Id]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206114416_InitialSqlServer'
)
BEGIN
    CREATE TABLE [Modifiers] (
        [Id] int NOT NULL IDENTITY,
        [Name] nvarchar(850) COLLATE Latin1_General_100_CI_AS NOT NULL,
        [ModifierGroupId] int NOT NULL,
        [Description] nvarchar(100) NULL,
        [IsActive] bit NOT NULL,
        [CreatedAtUtc] datetime2 NOT NULL,
        [CreatedBy] nvarchar(256) NULL,
        [ModifiedAtUtc] datetime2 NULL,
        [ModifiedBy] nvarchar(256) NULL,
        CONSTRAINT [PK_Modifiers] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_Modifiers_ModifierGroups_ModifierGroupId] FOREIGN KEY ([ModifierGroupId]) REFERENCES [ModifierGroups] ([Id]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206114416_InitialSqlServer'
)
BEGIN
    CREATE TABLE [OrderItems] (
        [Id] int NOT NULL IDENTITY,
        [OrderId] int NOT NULL,
        [MenuItemId] int NOT NULL,
        [MenuItemName] nvarchar(850) COLLATE Latin1_General_100_CI_AS NOT NULL,
        [Quantity] int NOT NULL,
        CONSTRAINT [PK_OrderItems] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_OrderItems_Orders_OrderId] FOREIGN KEY ([OrderId]) REFERENCES [Orders] ([Id]) ON DELETE CASCADE
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206114416_InitialSqlServer'
)
BEGIN
    CREATE TABLE [Pantries] (
        [Id] int NOT NULL IDENTITY,
        [Name] nvarchar(850) COLLATE Latin1_General_100_CI_AS NOT NULL,
        [FloorId] int NOT NULL,
        [Side] int NULL,
        [IsActive] bit NOT NULL,
        [IsDeviceActive] bit NOT NULL,
        [CreatedAtUtc] datetime2 NOT NULL,
        [CreatedBy] nvarchar(256) NULL,
        [ModifiedAtUtc] datetime2 NULL,
        [ModifiedBy] nvarchar(256) NULL,
        CONSTRAINT [PK_Pantries] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_Pantries_Floors_FloorId] FOREIGN KEY ([FloorId]) REFERENCES [Floors] ([Id]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206114416_InitialSqlServer'
)
BEGIN
    CREATE TABLE [MenuItemImages] (
        [MenuItemId] int NOT NULL,
        [ContentType] nvarchar(100) NOT NULL,
        [Data] varbinary(max) NOT NULL,
        [UpdatedAtUtc] datetime2 NOT NULL,
        CONSTRAINT [PK_MenuItemImages] PRIMARY KEY ([MenuItemId]),
        CONSTRAINT [FK_MenuItemImages_MenuItems_MenuItemId] FOREIGN KEY ([MenuItemId]) REFERENCES [MenuItems] ([Id]) ON DELETE CASCADE
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206114416_InitialSqlServer'
)
BEGIN
    CREATE TABLE [MenuItemModifierGroups] (
        [Id] int NOT NULL IDENTITY,
        [MenuItemId] int NOT NULL,
        [ModifierGroupId] int NOT NULL,
        [DisplayOrder] int NULL,
        [IsActive] bit NOT NULL,
        [CreatedAtUtc] datetime2 NOT NULL,
        [CreatedBy] nvarchar(256) NULL,
        [ModifiedAtUtc] datetime2 NULL,
        [ModifiedBy] nvarchar(256) NULL,
        CONSTRAINT [PK_MenuItemModifierGroups] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_MenuItemModifierGroups_MenuItems_MenuItemId] FOREIGN KEY ([MenuItemId]) REFERENCES [MenuItems] ([Id]) ON DELETE NO ACTION,
        CONSTRAINT [FK_MenuItemModifierGroups_ModifierGroups_ModifierGroupId] FOREIGN KEY ([ModifierGroupId]) REFERENCES [ModifierGroups] ([Id]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206114416_InitialSqlServer'
)
BEGIN
    CREATE TABLE [OrderItemModifiers] (
        [Id] int NOT NULL IDENTITY,
        [OrderItemId] int NOT NULL,
        [ModifierId] int NOT NULL,
        [ModifierName] nvarchar(850) COLLATE Latin1_General_100_CI_AS NOT NULL,
        [ModifierGroupId] int NULL,
        [DisplayOrder] int NULL,
        CONSTRAINT [PK_OrderItemModifiers] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_OrderItemModifiers_OrderItems_OrderItemId] FOREIGN KEY ([OrderItemId]) REFERENCES [OrderItems] ([Id]) ON DELETE CASCADE
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206114416_InitialSqlServer'
)
BEGIN
    CREATE TABLE [Rooms] (
        [Id] int NOT NULL IDENTITY,
        [Name] nvarchar(850) COLLATE Latin1_General_100_CI_AS NOT NULL,
        [FloorId] int NOT NULL,
        [PantryId] int NOT NULL,
        [LocationType] int NOT NULL,
        [SeatNumberAllocated] bit NOT NULL,
        [IsActive] bit NOT NULL,
        [CreatedAtUtc] datetime2 NOT NULL,
        [CreatedBy] nvarchar(256) NULL,
        [ModifiedAtUtc] datetime2 NULL,
        [ModifiedBy] nvarchar(256) NULL,
        CONSTRAINT [PK_Rooms] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_Rooms_Floors_FloorId] FOREIGN KEY ([FloorId]) REFERENCES [Floors] ([Id]) ON DELETE NO ACTION,
        CONSTRAINT [FK_Rooms_Pantries_PantryId] FOREIGN KEY ([PantryId]) REFERENCES [Pantries] ([Id]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206114416_InitialSqlServer'
)
BEGIN
    CREATE TABLE [Seats] (
        [Id] int NOT NULL IDENTITY,
        [Name] nvarchar(850) COLLATE Latin1_General_100_CI_AS NOT NULL,
        [RoomId] int NOT NULL,
        [LocationType] int NOT NULL,
        [IsActive] bit NOT NULL,
        [CreatedAtUtc] datetime2 NOT NULL,
        [CreatedBy] nvarchar(256) NULL,
        [ModifiedAtUtc] datetime2 NULL,
        [ModifiedBy] nvarchar(256) NULL,
        CONSTRAINT [PK_Seats] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_Seats_Rooms_RoomId] FOREIGN KEY ([RoomId]) REFERENCES [Rooms] ([Id]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206114416_InitialSqlServer'
)
BEGIN
    CREATE TABLE [LocationQrImages] (
        [Id] int NOT NULL IDENTITY,
        [RoomId] int NULL,
        [SeatId] int NULL,
        [ContentType] nvarchar(100) NOT NULL,
        [Data] varbinary(max) NOT NULL,
        [Width] int NOT NULL,
        [Height] int NOT NULL,
        [OriginalFileName] nvarchar(260) NULL,
        [DecodedText] nvarchar(4000) NULL,
        [LinkAtUpload] nvarchar(4000) NOT NULL,
        [Verification] int NOT NULL,
        [UploadedAtUtc] datetime2 NOT NULL,
        [UploadedBy] nvarchar(256) NULL,
        CONSTRAINT [PK_LocationQrImages] PRIMARY KEY ([Id]),
        CONSTRAINT [CK_LocationQrImage_OneLocation] CHECK (([RoomId] IS NOT NULL AND [SeatId] IS NULL) OR ([RoomId] IS NULL AND [SeatId] IS NOT NULL)),
        CONSTRAINT [FK_LocationQrImages_Rooms_RoomId] FOREIGN KEY ([RoomId]) REFERENCES [Rooms] ([Id]) ON DELETE CASCADE,
        CONSTRAINT [FK_LocationQrImages_Seats_SeatId] FOREIGN KEY ([SeatId]) REFERENCES [Seats] ([Id]) ON DELETE CASCADE
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206114416_InitialSqlServer'
)
BEGIN
    CREATE INDEX [IX_AspNetRoleClaims_RoleId] ON [AspNetRoleClaims] ([RoleId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206114416_InitialSqlServer'
)
BEGIN
    EXEC(N'CREATE UNIQUE INDEX [RoleNameIndex] ON [AspNetRoles] ([NormalizedName]) WHERE [NormalizedName] IS NOT NULL');
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206114416_InitialSqlServer'
)
BEGIN
    CREATE INDEX [IX_AspNetUserClaims_UserId] ON [AspNetUserClaims] ([UserId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206114416_InitialSqlServer'
)
BEGIN
    CREATE INDEX [IX_AspNetUserLogins_UserId] ON [AspNetUserLogins] ([UserId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206114416_InitialSqlServer'
)
BEGIN
    CREATE INDEX [IX_AspNetUserRoles_RoleId] ON [AspNetUserRoles] ([RoleId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206114416_InitialSqlServer'
)
BEGIN
    CREATE INDEX [EmailIndex] ON [AspNetUsers] ([NormalizedEmail]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206114416_InitialSqlServer'
)
BEGIN
    EXEC(N'CREATE UNIQUE INDEX [UserNameIndex] ON [AspNetUsers] ([NormalizedUserName]) WHERE [NormalizedUserName] IS NOT NULL');
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206114416_InitialSqlServer'
)
BEGIN
    CREATE INDEX [IX_Floors_BuildingId] ON [Floors] ([BuildingId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206114416_InitialSqlServer'
)
BEGIN
    EXEC(N'CREATE UNIQUE INDEX [IX_LocationQrImages_RoomId] ON [LocationQrImages] ([RoomId]) WHERE [RoomId] IS NOT NULL');
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206114416_InitialSqlServer'
)
BEGIN
    EXEC(N'CREATE UNIQUE INDEX [IX_LocationQrImages_SeatId] ON [LocationQrImages] ([SeatId]) WHERE [SeatId] IS NOT NULL');
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206114416_InitialSqlServer'
)
BEGIN
    CREATE UNIQUE INDEX [IX_MenuItemModifierGroups_MenuItemId_ModifierGroupId] ON [MenuItemModifierGroups] ([MenuItemId], [ModifierGroupId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206114416_InitialSqlServer'
)
BEGIN
    CREATE INDEX [IX_MenuItemModifierGroups_ModifierGroupId] ON [MenuItemModifierGroups] ([ModifierGroupId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206114416_InitialSqlServer'
)
BEGIN
    CREATE INDEX [IX_MenuItems_MenuCategoryId] ON [MenuItems] ([MenuCategoryId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206114416_InitialSqlServer'
)
BEGIN
    CREATE INDEX [IX_Modifiers_ModifierGroupId] ON [Modifiers] ([ModifierGroupId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206114416_InitialSqlServer'
)
BEGIN
    CREATE INDEX [IX_OrderItemModifiers_OrderItemId] ON [OrderItemModifiers] ([OrderItemId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206114416_InitialSqlServer'
)
BEGIN
    CREATE INDEX [IX_OrderItems_MenuItemId] ON [OrderItems] ([MenuItemId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206114416_InitialSqlServer'
)
BEGIN
    CREATE INDEX [IX_OrderItems_OrderId] ON [OrderItems] ([OrderId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206114416_InitialSqlServer'
)
BEGIN
    CREATE INDEX [IX_Orders_OrderDateUtc] ON [Orders] ([OrderDateUtc]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206114416_InitialSqlServer'
)
BEGIN
    CREATE INDEX [IX_Orders_PantryId_OrderDateUtc] ON [Orders] ([PantryId], [OrderDateUtc]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206114416_InitialSqlServer'
)
BEGIN
    CREATE UNIQUE INDEX [IX_Orders_PublicToken] ON [Orders] ([PublicToken]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206114416_InitialSqlServer'
)
BEGIN
    CREATE INDEX [IX_Pantries_FloorId] ON [Pantries] ([FloorId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206114416_InitialSqlServer'
)
BEGIN
    CREATE INDEX [IX_Rooms_FloorId] ON [Rooms] ([FloorId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206114416_InitialSqlServer'
)
BEGIN
    CREATE INDEX [IX_Rooms_PantryId] ON [Rooms] ([PantryId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206114416_InitialSqlServer'
)
BEGIN
    CREATE INDEX [IX_Seats_RoomId] ON [Seats] ([RoomId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206114416_InitialSqlServer'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261206114416_InitialSqlServer', N'10.0.15');
END;

COMMIT;
GO

