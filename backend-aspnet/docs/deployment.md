# Single-Instance Production Deployment

## Topology

One production API instance only. Realtime and rate-limit state are in-memory; do not scale horizontally.

- 1x ASP.NET Core API container/process (port 8080)
- 1x PostgreSQL database
- 1x S3-compatible object storage bucket (R2/MinIO)
- LiveKit service (optional, for calls)
- Reverse proxy terminating TLS and forwarding to the API

No Kubernetes, Redis, or multi-instance infrastructure.

## Required environment variables

- `ConnectionStrings__Default` (PostgreSQL connection string; required)
- `Jwt__SigningKey` (>=32 chars; required)
- `Cors__Origins__0` (exact frontend HTTPS origin; required)
- `Storage__Endpoint` or `Storage__ServiceUrl`
- `Storage__Region`, `Storage__Bucket`, `Storage__AccessKey`, `Storage__SecretKey`
- `LiveKit__Url`, `LiveKit__ApiKey`, `LiveKit__ApiSecret` (if calls enabled)
- `ForwardedHeaders__KnownProxies` / `KnownNetworks` (reverse proxy)

Secrets must never be committed; use env vars or a secret store. Missing/invalid required secrets fail fast at startup. Development fallback URLs are not used in production.

## Migration procedure

API startup never applies migrations; it refuses startup if pending. Controlled steps:

1. Verify DB backup exists (pg_dump custom format).
2. Confirm target DB and current migration (`migrations list`).
3. Review pending migrations (`has-pending-model-changes`).
4. Generate SQL: `dotnet dotnet-ef migrations script --idempotent ... --output migration-review.sql`; inspect.
5. Apply via `psql --set ON_ERROR_STOP=on --file=migration-review.sql` (separate controlled op, no EF tooling in runtime image).
6. Verify schema (`migrations list` shows none pending).
7. Seed system records: `dotnet run -- --seed-system`.
8. Start API; verify `/health/ready`.

Do not use Down migrations for rollback. Rollback = restore from backup.

## Backup and restore

- Backup: `pg_dump --format=custom --file=chatroom-<timestamp>.dump ...`
- Verify: `pg_restore --list` and checksum.
- Restore to isolated DB: `pg_restore --create --dbname=postgres chatroom-<timestamp>.dump` into a new database.
- Post-restore: run `migrations list`; start API against restored DB; check `/health/ready`.
- Limitations: point-in-time recovery only if hosting supports WAL archiving; not assumed here. No destructive ops on production.

## Health endpoints

- `GET /health/live` -> 200 while process responds (no DB check).
- `GET /health/ready` -> 200 only when PostgreSQL reachable and no pending migrations; 503 otherwise.

Docker healthcheck uses `/health/live`.

## Startup and shutdown

- Start: run `dotnet ChatRoom.Api.dll` against the already-migrated and seeded database. The API does **not** apply migrations at startup; it refuses to start if schema migrations are pending (see Migration procedure).
- Shutdown: stop process; in-flight requests drain via ASP.NET.

## Single-instance limitations

- In-memory realtime and rate limiting; cannot horizontally scale.
- No distributed session/state.
- Restart drops in-memory state.
- Single point of failure; rely on process supervisor restart + DB backups.
