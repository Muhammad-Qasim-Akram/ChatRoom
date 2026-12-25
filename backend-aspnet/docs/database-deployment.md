# Database migration workflow

The API process does not execute EF Core migrations. Keep the existing migration files and `__EFMigrationsHistory` table intact; do not squash or recreate history. The local EF tool is pinned by `dotnet-tools.json`.

## Local development

From `backend-aspnet/` in PowerShell:

```powershell
$env:ConnectionStrings__Default = "Host=localhost;Port=5432;Database=chatapp_db;Username=postgres;Password=YOUR_PASSWORD"
dotnet tool restore
dotnet dotnet-ef migrations list --project src/ChatRoom.Api --startup-project src/ChatRoom.Api
dotnet dotnet-ef migrations has-pending-model-changes --project src/ChatRoom.Api --startup-project src/ChatRoom.Api
dotnet dotnet-ef database update --project src/ChatRoom.Api --startup-project src/ChatRoom.Api
dotnet run --project src/ChatRoom.Api
```

API startup checks for pending migrations and refuses to continue with their IDs in the error message; it never applies them. When the schema is current, it creates or refreshes the Robot system user/profile. To initialize those records without starting the listener, run `dotnet run --project src/ChatRoom.Api -- --seed-system` after applying migrations. Startup and the seed-only command perform only read-only migration status checks plus application data seeding; neither changes schema.

For a new migration, create it with `dotnet dotnet-ef migrations add <Name> --project src/ChatRoom.Api --startup-project src/ChatRoom.Api`, then inspect the generated migration and model snapshot. Do not apply it automatically from the API.

## Controlled production deployment

1. Back up the target database with the deployment’s approved PostgreSQL backup tool and verify the backup completed. For example, with the `PGHOST`, `PGPORT`, `PGDATABASE`, and `PGUSER` variables set for the target:

   ```powershell
   pg_dump --format=custom --file=chatroom-before-migration.dump --host=$env:PGHOST --port=$env:PGPORT --username=$env:PGUSER $env:PGDATABASE
   ```
2. Generate an idempotent SQL script and review it with the database owner:

   ```powershell
   dotnet dotnet-ef migrations script --idempotent --project src/ChatRoom.Api --startup-project src/ChatRoom.Api --output migration-review.sql
   ```

3. Apply the reviewed script as a controlled deployment step, using the approved PostgreSQL client and stopping on the first SQL error. For `psql`, set `PGHOST`, `PGPORT`, `PGDATABASE`, and `PGUSER` to the same target:

   ```powershell
   psql --set ON_ERROR_STOP=on --file=migration-review.sql
   ```

   Do not run migrations against production from an API instance.
4. Inspect status with `dotnet dotnet-ef migrations list --project src/ChatRoom.Api --startup-project src/ChatRoom.Api`. Confirm expected migrations show applied and none remain pending. Run `dotnet dotnet-ef migrations has-pending-model-changes --project src/ChatRoom.Api --startup-project src/ChatRoom.Api` to detect model changes that have no migration. A migration listed as pending means the schema is behind; an empty migration list means the assembly has no migrations and needs investigation.
5. Initialize system records once with `dotnet run --project src/ChatRoom.Api -- --seed-system`, then start API instances.
6. Verify the API health endpoint and a representative authenticated request before shifting traffic.

Set `ConnectionStrings__Default` in the controlled deployment environment for EF commands. The design-time factory reads the connection string from environment variables and appsettings; it does not read user-secrets. Use `PGHOST`, `PGPORT`, `PGDATABASE`, `PGUSER`, and a protected `PGPASSWORD` source for the `pg_dump`/`psql` examples. Never point these variables at production during local development or test runs.

For rolling deployments, prefer expand-and-contract changes: add nullable columns/tables first, deploy code that can handle both schema versions, backfill if needed, and only remove old columns or constraints in a later deployment after old API instances are gone. Review lock duration, table rewrites, indexes, and rollback limits in the generated SQL before applying it.

## Health endpoints

The API exposes unauthenticated infrastructure endpoints:

- `GET /health/live` returns 200 while the process can respond. It does not check the database, so a temporary PostgreSQL outage does not cause an orchestrator to restart the process.
- `GET /health/ready` returns 200 only when PostgreSQL is reachable and no EF Core migrations are pending. It returns 503 when the database is unavailable or required migrations are pending. Optional services such as LiveKit and email delivery are not part of readiness.

Docker images use `/health/live` for the container healthcheck. Reverse proxies and future orchestrators may use `/health/live` for liveness and `/health/ready` for readiness. Neither endpoint returns connection strings, secrets, or internal exception details.

The Robot user is created only when missing. Existing Robot user fields are left as stored. Its profile is created if missing; on each normal API startup or explicit seed command, an existing profile is marked online and its `LastSeen` is refreshed. Its existing Bio and other fields are preserved. Seeding requires the schema to have already been migrated.
