# POS Example: SQL Server + ASP.NET Core (C#) + React Web (Vite)

The companion repo for the PowerSync guide *Migrating a SQL Server and React Web Point of Sale App to Offline-First*. A point-of-sale app for a coffee counter: a terminal (a browser) shows the catalog, builds a cart, records sales and refunds, and lists the store's recent sales from every terminal.

| Branch | State |
|---|---|
| `main` | The starting point: an **online-only** REST app. SQL Server 2022, an ASP.NET Core minimal API in C# (.NET 10, EF Core), a Vite + React + TypeScript app that calls the API for every read and write. See [SPEC.md](SPEC.md). |
| `powersync-backend` | Adds the PowerSync Service: SQL Server CDC and a replication login (`db/powersync.sql`), Sync Streams, the API's JWKS for auth, and an idempotent `POST /api/sales`. The `main` app still works. See [SPEC_POWERSYNC_EXISTING_API.md](SPEC_POWERSYNC_EXISTING_API.md). |
| `powersync-react` | Makes the app offline-first: the PowerSync Web SDK and React hooks, local reads, writes through the upload queue, a sync status line, and a banner for rejected writes. |

## Prerequisites

- Docker. SQL Server has no arm64 image: on Apple Silicon it runs under emulation (`platform: linux/amd64`; Docker Desktop's Rosetta setting makes it faster).
- Node.js 20+ with Corepack (`corepack enable`), for pnpm.
- A current Chromium-based browser (Chrome, Edge).

## Run it

```bash
cp .env.template .env               # local-development passwords; edit if you like
docker compose up -d --build        # SQL Server, the API on :8081 (on the PowerSync branches, PowerSync on :8090)
cd app && pnpm install --frozen-lockfile
pnpm dev                            # http://localhost:5173
```

The first `up` pulls about 2 GB of images; SQL Server takes 10–20 s to start. The app makes up a terminal ID on first launch and keeps it in `localStorage`, so two tabs of one browser profile are one terminal. For a second terminal, use a second browser profile (or a guest window). Every terminal is in the same store.

## The back office

There's no admin UI. Change the catalog with SQL, as `sa` (the password is in `.env`, and the container already has it):

```bash
sql() { docker compose exec -T sqlserver sh -c '/opt/mssql-tools18/bin/sqlcmd -C -S localhost -U sa -P "$MSSQL_SA_PASSWORD" -d pos -Q "$1"' sh "$1"; }
sql "UPDATE products SET price = 4.75 WHERE sku = 'LATTE'"
sql "UPDATE products SET active = 0 WHERE sku = 'BAGEL'"
```

On `main` and `powersync-backend`, the app shows these after **Refresh**. On `powersync-react`, they arrive on their own within a few seconds.

## Switching branches

After `git switch`, run `docker compose up -d --build` again (and `pnpm install --frozen-lockfile` in `app/` when going to `powersync-react`). Going from `main` to a PowerSync branch keeps your data: `db/powersync.sql` runs on every `up` and enables CDC on the existing database. To see a terminal offline on `powersync-react`, stop the API and PowerSync (`docker compose stop server powersync`) and start them again with `docker start sqlserver-react-web-pos-server-1 sqlserver-react-web-pos-powersync-1`; the page itself keeps being served by `pnpm dev`.

## Checks

To check the API: `scripts/contract-check.sh` (and on the PowerSync branches, `scripts/retry-check.sh`). To start over with an empty database: `docker compose down -v`.
