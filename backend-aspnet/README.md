# ChatRoom API — ASP.NET Core (migration target)

ASP.NET Core Web API (**.NET 10 LTS**) that replaces the Django backend in `../backend`.
The Django project is **not modified** and stays runnable until this one is verified.

This is the **Phase 1** deliverable: solution, DbContext, entities, initial migration,
config wiring. Auth, endpoints, and realtime come in later phases (see `../MIGRATION_PLAN.md`).

## Layout
```
backend-aspnet/
├─ ChatRoom.sln
├─ dotnet-tools.json          # local dotnet-ef (10.0.0)
└─ src/ChatRoom.Api/
   ├─ Program.cs              # DI, middleware pipeline, Swagger, CORS
   ├─ appsettings.json        # non-secret config (connection string empty on purpose)
   ├─ Data/
   │  ├─ AppDbContext.cs      # EF Core context (= Django models + DB connection)
   │  ├─ Configurations.cs    # Fluent API: table/column names match Django exactly
   │  ├─ DesignTimeDbContextFactory.cs  # used only by `dotnet ef`
   │  └─ Entities/            # User, UserProfile, Room, Message, MessageReaction, Notification, RefreshToken
   └─ Migrations/             # InitialCreate (matches Django schema + new refresh_tokens)
```

## Prerequisites
- .NET 10 SDK (`dotnet --list-sdks` should show 10.x)
- PostgreSQL (any local/empty database is fine — there is no data to preserve)

## Configure the connection string (never hardcoded)
```powershell
dotnet user-secrets set "ConnectionStrings:Default" "Host=localhost;Port=5432;Database=chatapp;Username=postgres;Password=YOUR_PASSWORD"
```
Run that inside `src/ChatRoom.Api`. Alternatively set the environment variable
`ConnectionStrings__Default`.

## Run
```powershell
# Apply migrations explicitly before first startup or after a schema change.
dotnet tool restore
$env:ConnectionStrings__Default = "Host=localhost;Port=5432;Database=chatapp;Username=postgres;Password=YOUR_PASSWORD"
dotnet dotnet-ef migrations list --project src/ChatRoom.Api --startup-project src/ChatRoom.Api
dotnet dotnet-ef database update --project src/ChatRoom.Api --startup-project src/ChatRoom.Api
dotnet run --project src/ChatRoom.Api
# Swagger UI: https://localhost:<port>/swagger
```
The API does not run migrations during startup; it reports pending migration
IDs and refuses startup until they are applied. Normal startup performs the
idempotent Robot user/profile seed after the schema is ready. To run just that
seed before starting the listener, use `dotnet run --project src/ChatRoom.Api -- --seed-system`.

## File sharing

The React app defaults to the local ASP.NET API at `http://localhost:5086/api`
and WebSocket at `ws://localhost:5086`. Override these at build time with
`REACT_APP_API_URL` and `REACT_APP_WS_URL` when the frontend and API are deployed
on different hosts.

File bytes are uploaded directly from the browser to S3-compatible storage using
presigned multipart URLs. For Cloudflare R2, create a bucket and an API token scoped
to that bucket with **Object Read** and **Object Write** permissions. Configure the
API from `src/ChatRoom.Api` using user-secrets:

```powershell
dotnet user-secrets set "Storage:Endpoint" "https://<ACCOUNT_ID>.r2.cloudflarestorage.com"
dotnet user-secrets set "Storage:Region" "auto"
dotnet user-secrets set "Storage:Bucket" "chatroom-buc"
dotnet user-secrets set "Storage:AccessKey" "<R2_ACCESS_KEY_ID>"
dotnet user-secrets set "Storage:SecretKey" "<R2_SECRET_ACCESS_KEY>"
```

Do not commit these values or put production credentials in a development machine's
user-secrets. When using `Storage:Endpoint`, leave `Storage:ServiceUrl` unset; a
non-empty `ServiceUrl` takes precedence over `Endpoint`. The equivalent environment
variables are `Storage__Endpoint`, `Storage__Region`, `Storage__Bucket`,
`Storage__AccessKey`, and `Storage__SecretKey`.

Configure the R2 bucket's CORS policy separately from API CORS. For local
development, allow origin `http://localhost:3000`, methods `GET`, `PUT`, and `HEAD`,
allow the request headers required by the browser (using `*` is supported), and
expose the `ETag` response header. `ETag` must be exposed for multipart upload
completion. For production, add the exact HTTPS frontend origin to the production
bucket's CORS rule. Keep development and production buckets and API tokens separate.

Local MinIO remains available for development without R2:

```powershell
docker compose up -d minio
dotnet user-secrets set "Storage:ServiceUrl" "http://localhost:9000"
dotnet user-secrets set "Storage:AccessKey" "minioadmin"
dotnet user-secrets set "Storage:SecretKey" "minioadmin"
dotnet user-secrets set "Storage:Bucket" "chatroom"
dotnet user-secrets set "Storage:Region" "us-east-1"
```

For the API, production must separately set `Cors__Origins__0` (and additional
indexed values for additional origins) to the exact frontend origin. The API
intentionally does not allow every origin.

If an upload fails, inspect the browser Network panel: `/api/files/init` and
`/complete` failures are API/storage errors; a failed presigned `PUT` is usually
bucket CORS, permissions, or an expired URL. Storage SDK failures return `503`
with a `Retry-After` header. An `Access Denied` on `/api/files/init` is a
server-to-R2 token, bucket-scope, or permission problem; bucket CORS only affects
browser requests to presigned URLs. Check the API logs for the underlying exception.

## Migrations
```powershell
# from backend-aspnet/ (so the local tool is found)
dotnet tool restore
dotnet dotnet-ef migrations list --project src/ChatRoom.Api --startup-project src/ChatRoom.Api
dotnet dotnet-ef migrations has-pending-model-changes --project src/ChatRoom.Api --startup-project src/ChatRoom.Api
dotnet dotnet-ef migrations script --idempotent --project src/ChatRoom.Api --startup-project src/ChatRoom.Api --output migration-review.sql
dotnet dotnet-ef database update --project src/ChatRoom.Api --startup-project src/ChatRoom.Api
# only when intentionally creating a new schema migration
dotnet dotnet-ef migrations add <Name> --project src/ChatRoom.Api --startup-project src/ChatRoom.Api
```
Set `ConnectionStrings__Default` in the current shell for EF commands. The
design-time factory does not read user-secrets. `migrations list` reports
applied and pending versions; `has-pending-model-changes` detects model drift;
`database update` applies pending migrations and
is safe to repeat. Review generated SQL before applying it to a shared or
production database. See `docs/database-deployment.md` for the controlled
production sequence and rolling-deployment guidance.

## Tests
```powershell
cd backend-aspnet
dotnet test
```
xUnit unit tests (password hasher, slugify, token rotation, realtime) + integration tests
(SQLite in-memory) for every auth/chat endpoint. See `TEST_COMPARISON.md` for the
endpoint-by-endpoint Django vs ASP.NET comparison.

## Notes / differences from Django (so far)
- Table & column names are identical to Django (`auth_user`, `chat_*`), so the schema is familiar.
- New table `refresh_tokens` added for refresh-token rotation/revocation (Django had none).
- The EF-generated join table `chat_room_members` uses EF default columns (`MembersId`, `RoomsId`);
  harmless because the DB is empty and Django does not read it.
- `System.Security.Cryptography.Pkcs` / `SQLitePCLRaw` (transitive) show NuGet advisory warnings; not used by app code.
