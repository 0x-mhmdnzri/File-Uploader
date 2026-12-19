# EF Core migrations

این راهنما schema دیتابیس SQLite را پوشش می‌دهد.

> **Current state (checked 2026-12):** the migration classes in `Data/Migrations` have no
> `[DbContext(typeof(AppDbContext))]` attribute (and `AddContentFingerprint` has no `[Migration]` attribute), so EF
> discovers no migrations and boot takes the `EnsureCreated` path. Columns added after the first release
> (`ContentFingerprint`, `ContentXxh128`, `DuplicateOfId`) are added to existing SQLite files by
> `DatabaseBootstrap.AddMissingColumnsAsync` at startup. Registering the migrations later needs the baseline step
> below for every existing database.

Boot runs **`Database.MigrateAsync()`** when migrations are discovered, otherwise `EnsureCreated`.

## Layout

```
WebApi/Data/
  AppDbContext.cs
  AppDbContextFactory.cs          # design-time (Sqlite)
  Migrations/
    20260815120000_InitialUploadSessions.cs
    AppDbContextModelSnapshot.cs
```

## Apply

Automatic on API startup (SQLite is the only provider).

Manual:

```bash
dotnet ef database update --project WebApi
```

## Add a new migration

```bash
dotnet tool install -g dotnet-ef   # once
dotnet ef migrations add <Name> --project WebApi --output-dir Data/Migrations
```

## Upgrading from EnsureCreated lab DBs

Old Sqlite files have tables **without** `__EFMigrationsHistory`. Options:

1. **Lab wipe (simplest):** delete `uploads.db` and restart.
2. **Baseline:** create history and mark initial migration applied:

```bash
dotnet ef database update 0 --project WebApi   # if empty
# or insert into __EFMigrationsHistory after creating the table manually
```

Same-host multi-instance: every replica opens the same SQLite file; EF Core's migration lock lets only one apply pending migrations.

## Dual provider note

Initial migration is written with CLR types (no hardcoded `TEXT`/`INTEGER`) .
