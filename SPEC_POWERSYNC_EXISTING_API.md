# POS App: Adding PowerSync, Keeping SQL Server and the Existing API

## Purpose

Take the baseline (`main`, see `SPEC.md`) and make the terminal work offline with PowerSync, while:

- keeping SQL Server as the source of truth, with the same tables and indexes
- keeping the ASP.NET Core API as the only write path: the app's mutation uploader calls the existing `POST /api/sales`
- keeping the refund rule (a sale can only be refunded once, else `409`) on the server, unchanged
- keeping the back office as plain SQL. Its changes now reach terminals through CDC, with no Refresh

The diff is what the article walks through, so **aim for the least code that shows the idea**. Production hardening goes in one-line `// Production:` comments, not code. No test-only code in the app or server: drive tests from outside (curl, `sqlcmd`, Playwright).

Two stacked branches, so each diff stays focused:

- **`powersync-backend`** (off `main`): sections 1–3. The app is unchanged and still works.
- **`powersync-react`** (off `powersync-backend`): section 4.

The PowerSync side follows the phase 1 recipe (the content engine's `articles/sqlserver-reactweb/recipe.md`); this spec doesn't re-decide it.

## What changes, in one table

| | Baseline (`main`) | After |
|---|---|---|
| Reads | `GET /api/products`, `GET /api/sales` | Watched queries on local SQLite in the browser (OPFS) |
| Writes | `POST /api/sales`; fails offline | Local write → upload queue → mutation uploader → the same `POST` |
| Back-office changes | Seen after Refresh | CDC → PowerSync → terminal, no action needed |
| Sale and line IDs | SQL Server's `NEWID()` | The device's `upper(uuid())`; the API stores them as `UNIQUEIDENTIFIER` |
| `sold_at` | Server time | Device time when the sale was rung up |
| Auth | RS256 + JWKS | **Unchanged.** PowerSync reads the same JWKS |
| SQL Server | Tables, indexes | Plus SQL Server Agent, CDC on the three synced tables, a `powersync_user` login and the `_powersync_checkpoints` table (`db/powersync.sql`). App tables unchanged |
| Infra | SQL Server + API | Plus the PowerSync Service and its bucket storage (MongoDB) |

## 1. SQL Server (`powersync-backend`)

- SQL Server 2019 or later, Standard, Enterprise or Developer (not Express): CDC needs SQL Server Agent. The `sqlserver` service gets `MSSQL_AGENT_ENABLED=true`.
- `db/powersync.sql`, the DBA's checklist, run as `sa` by a new one-shot `db-powersync` service after `db-init`. It's idempotent, so it runs on every `docker compose up`, on a new or an existing volume (switching from `main` needs no `down -v`). Following the docs' SQL Server setup:
  1. Fail loudly if SQL Server Agent isn't running (CDC would otherwise capture nothing, silently).
  2. `sys.sp_cdc_enable_db`, then `sys.sp_cdc_enable_table` on `products`, `sales`, `sale_lines`, each by name (`@role_name = 'cdc_reader'`, `@supports_net_changes = 0`).
  3. Login `powersync_user` (`CHECK_POLICY = ON`) with `VIEW SERVER PERFORMANCE STATE`; user in `pos` with `SELECT` on the three tables, `cdc_reader` membership, `SELECT` on schema `cdc`, `VIEW DATABASE PERFORMANCE STATE`.
  4. `dbo._powersync_checkpoints` (`id INT IDENTITY PK`, `last_updated DATETIME`) with CDC, and `SELECT, INSERT, UPDATE` on it for `powersync_user`. The Service writes to it to mark checkpoints in the CDC stream (also after each upload, for write checkpoints).
  5. Capture job: `sp_cdc_change_job @pollinginterval = 1, @maxtrans = 5000, @maxscans = 10` (the docs' recommendation; the default scans every 5 s), then restart the job, checking its state first (stopping or starting it in the wrong state raises Agent error 22022, which `sqlcmd -b` turns into a failed init).
  - `-- Production:` CDC keeps 3 days of changes by default (a longer Service outage means a resync); monitor transaction log growth.
- No changes to the app's tables. Delayed durability stays at its default (`DISABLED`).
- **Deviation (the `.env` convention, as `companion-repo.md` allows):** the `powersync_user` password is a literal local-development credential, `Powersync_password1`, in both `db/powersync.sql` and `powersync/service.yaml`, and isn't in `.env`. The article quotes both files; reading env would make the DBA's script depend on how it's run (`sqlcmd -v`); and the two must match. Every other password comes from `.env`.

**Acceptance criteria**
- `db-powersync` exits 0 on an empty volume and again on an existing one; its log ends with "pos is ready for PowerSync."
- `SELECT name, is_tracked_by_cdc FROM sys.tables` shows `products`, `sales`, `sale_lines` and `_powersync_checkpoints` with `1`.
- `SELECT IS_ROLEMEMBER('cdc_reader', 'powersync_user')` is 1; `powersync_user` isn't `sysadmin` or `db_owner`.

## 2. PowerSync Service (`powersync-backend`)

- `powersync`: `journeyapps/powersync-service:1.31.1` (newest stable on Docker Hub), config in `./powersync`, published on host port **8090**. Depends on `db-powersync` and `mongo-rs-init` done and `server` started.
- `mongo`: `mongo:8.0.40`, a single-node replica set (`mongo-rs-init` one-shot), the Service's bucket storage. Internal to Compose: no host port, no password (nothing outside Compose reaches it).
- `powersync/service.yaml`: `type: mssql`, `uri: mssql://powersync_user:…@sqlserver:1433/pos`, `schema: dbo`, `additionalConfig.trustServerCertificate: true` (the container's self-signed certificate; `# Production:` use a trusted certificate); storage `type: mongodb`, `uri: mongodb://mongo:27017/powersync`; `client_auth.jwks_uri: http://server:8081/.well-known/jwks.json`, `audience: ["pos-api"]`. **No `sa`** in the Service's config. CDC polling defaults (`pollingIntervalMs: 1000`, `pollingBatchSize: 10`).
- The Service needs no CORS setting: it allows any origin, so the browser at `http://localhost:5173` reaches `:8090` as is.
- `powersync/sync-config.yaml` (Sync Streams, edition 3):
  - `catalog`: `SELECT * FROM products WHERE active = true`, auto-subscribed. Taking a product off sale removes it from terminals.
  - `store_sales`: `sales` and `sale_lines` `WHERE store_id = auth.parameter('store_id')`, auto-subscribed. Partitioned by the `store_id` column on each table, no join. `# Production:` this grows forever.
  - Each replicated table is listed by name and has CDC (section 1).
- Wire formats (edition 3, checked in the raw stream): `UNIQUEIDENTIFIER` → **upper-case** dashed text; `DECIMAL(10,2)` → JSON number (`3.5`); `DATETIME2(3)` → `2026-12-21T13:12:09.954000000Z` (always 9 fractional digits, `T`, `Z`); `BIT` → `1`/`0`; `INT` → a JSON float (`1.0`), cast by the client's `integer` column.

**Acceptance criteria**
- `powersync` becomes healthy; its log shows the snapshot of the three tables, `CDC polling started with interval of 1000ms`, then `Activated new replication stream`. No permission errors.
- An API token is accepted by `POST /sync/stream`; a garbage token gets `401`.
- The raw stream (`raw_data: true`) shows the wire formats above.
- `sys.dm_exec_sessions` shows the Service connected as `powersync_user` (program `powersync/1.31.1`).

## 3. Server change (`powersync-backend`)

`POST /api/sales` accepts the device's IDs and time, and is safe to repeat. Nothing else changes: no auth change, no new endpoint, `GET`s kept (the article says "your API stays").

- `SaleRequest` gains optional `Guid? Id`, `DateTimeOffset? SoldAt` (ISO UTC; 9 fractional digits parse) and a line `Guid? Id`. Money may come as a string (`"9.00"`, the new app) or a number (old app versions): `[JsonNumberHandling(AllowReadingFromString)]` on the two `decimal` properties, so both parse straight into `decimal`, invariantly; `"nine"` or `"8,85"` fails JSON binding → `400`, not a `500` the device would retry forever. Old app versions that don't send IDs still work: `Guid.Empty` / `default(DateTime)` tell EF to leave the columns to `NEWID()` and `SYSUTCDATETIME()`, as on `main`.
- Order, in the same transaction:
  1. **If a sale with this `id` exists, return `200 { id }` before any business rule.** A retried refund must not get *"This sale was already refunded."* for itself.
  2. The refund rule, unchanged: the `UPDLOCK, HOLDLOCK` read (`404`), then "already refunded?" (`409`), now ignoring a refund with this request's own `id` (`s.Id != request.Id`): a concurrent copy of the same refund waits on the lock, then mustn't see its twin as "already refunded".
  3. Insert the sale and its lines. A duplicate-key `SqlException` (2627 primary key, 2601 unique index; the inner exception of EF's `DbUpdateException`) for a request with an `id`: roll back; if the sale's own row exists, a concurrent copy committed first → `200`; otherwise a line ID is taken → `400` with the `{ "error" }` body.
- `// Production:` comments, not code: an `id` that exists for another store or terminal (return `400`), checking `sold_at` against a wrong device clock.
- Guids go out in lower case (System.Text.Json); the device's are upper case. The device compares case-insensitively wherever it needs to (only in a `// Production:` note: it doesn't read the response).

**Acceptance criteria** (`scripts/retry-check.sh`)
- Same `id` twice: `201`, then `200`. One row in `sales`, one set of lines.
- Five concurrent copies of a new sale: one `201`, the rest `200`, one row.
- A new sale `id` with a line `id` that's already stored: `400`, nothing stored.
- Refund `R1` of sale `S`: `201`. Retry `R1`: `200`. A new refund `R2` of `S`: `409`.
- Five concurrent copies of one new refund: one `201`, the rest `200`, one refund. (Never a `409` for its own copy.)
- Five concurrent *different* refunds of one sale: one `201`, four `409`, one refund.
- `sold_at` 3 hours ago is stored as given (UTC, milliseconds); `"9.00"` / `"4.50"` are stored as `9.00` / `4.50`.
- A request without `id`/`sold_at` behaves exactly as on `main`. `"total":"nine"` and `"total":"8,85"`: `400`.
- No `500` in the server log. `scripts/contract-check.sh` still passes, and the unchanged `main` app works against this API.

## 4. App (`powersync-react`)

- Dependencies `@powersync/web` 2.7.2 and `@powersync/react` 2.3.1, exact pins (the API used here needs `@powersync/web` 2.6.0 or later: the authenticator/uploader `connect()` options came in 2.6.0). `@powersync/common` 2.5.1 comes in as their peer. No install scripts needed.
- `vite.config.ts`: `optimizeDeps.exclude: ['@powersync/web']` and `worker.format: 'es'` (the SDK ships web workers and WebAssembly). No other plugin, no COOP/COEP headers.
- `POWERSYNC_URL = 'http://localhost:8090'`, no trailing slash (the SDK rejects one).
- **Schema** (`src/schema.ts`): only the columns the app reads. `products(sku, name, price real)`, `sales(terminal_id, sold_at, total real, kind, original_sale_id)`, `sale_lines(sale_id, product_id, qty integer, unit_price real)`. `DECIMAL` syncs as a number, so money columns are `real`; the cart still adds up in integer cents.
- **Database** (`src/powersync.ts`): one `PowerSyncDatabase` at module scope, `dbFilename: 'pos.db'`, **`vfs: WASQLiteVFS.OPFSCoopSyncVFS`** (OPFS; works across tabs on every major browser, Safari included) set explicitly, not `'auto'`: where OPFS isn't available, `'auto'` falls back to an in-memory database and sales rung up then would vanish on reload; the explicit VFS fails instead. Chrome's shared sync worker (on by default) gives every tab of the profile the same database and one Service connection.
- **Connect** at startup (`startSync()` in `main.tsx`, not awaited) with `db.connect({ powerSyncEndpoint, authenticator, upload })`, the Web SDK's current API (the `PowerSyncBackendConnector` is the older way, slated for deprecation):
  - `authenticator`: an `Authenticator` object whose `resolveCredentials()` returns the API's own token (cached in `api`, fetched on first use) and whose `invalidateCredentials()` clears it.
  - `upload`: `uploadSale`, a `MutationUploader`.
  - Works offline; keeps retrying. `navigator.storage.persist()` once at startup, with a `// Production:` line (ask for persistent storage so the browser doesn't evict queued sales).
  - `<PowerSyncContext.Provider value={db}>` around the app.
- **`uploadSale`** (`src/uploader.ts`): one local transaction (a sale or refund, plus its lines) → one `POST /api/sales` with the local IDs and `sold_at`, money as strings with two decimals (`toFixed(2)`: `opData` holds JS numbers for `real` columns). Classification: `2xx` applied; `401` the `Api` class already retried with a new token, so throw and let the SDK retry; `408`, `429`, `5xx`, network error or timeout: throw, never complete; any other `4xx`: rejected and removed from the queue: remember the error for the banner and complete the transaction. `// Production:` keep rejected writes (a local-only table or a dead-letter table on the server); treat a 4xx as a rejection only if it carries the API's own error body; complete only when the response is the API's own.
- **Reads:** `useQuery` for the catalog and the recent sales (same SQL shape as the API's `GET /api/sales`). Remove the Refresh button, the `GET` calls and their types, the load-after-write code and the "couldn't reach the server" path.
- **Writes:** one `db.writeTransaction` per sale: `SELECT upper(uuid())` for the sale's ID, `upper(uuid())` inside each line's `INSERT` (upper case: SQL Server's `UNIQUEIDENTIFIER` syncs back in upper case, and a lower-case local ID would come back as a second row), `sold_at = strftime('%Y-%m-%dT%H:%M:%f', 'now') || '000000Z'` (the replicated `DATETIME2` format, byte for byte, so local and synced rows sort together). A refund is one `INSERT`. No HTTP call, no error path for the network.
- **Status line** (`data-testid="sync_status"`), no count: *"Offline."* / *"Offline. Changes pending."* / *"Changes pending."* (connected but uploads failing), hidden otherwise. Connected from `useStatus()`; pending = `SELECT EXISTS (SELECT 1 FROM ps_crud)` through `useQuery`.
- **Rejection banner** (`data-testid="banner"`): *"Refund not saved. This sale was already refunded."* Dismissable; only the latest kept (a small external store read with `useSyncExternalStore`). `// Production:` lost on restart.

## 5. Acceptance checks

Chromium (Playwright 1.63, persistent profiles: one per terminal), everything in Docker, starting from `docker compose down -v`, a fresh profile, `pnpm install --frozen-lockfile` and `pnpm dev`. "No network" = stop `server` and `powersync` (`docker compose stop server powersync`; start them again with `docker start sqlserver-react-web-pos-server-1 sqlserver-react-web-pos-powersync-1`, since `docker compose start` would also re-run the one-shot init containers). The page itself stays served by Vite (no service worker).

1. **Online basics.** 8 products. Ring up a sale: it shows at once, uploads, SQL Server has the device's IDs (equal, upper case) and `sold_at`, as `UNIQUEIDENTIFIER`, exact `DECIMAL` (3 × 2.95 = 8.85) and `DATETIME2`, and the synced-back row replaces the local one without a duplicate. No `GET /api/*` in the server log.
2. **Server change shows without refresh.** `UPDATE products SET price = 4.75 WHERE sku = 'LATTE'` → the new price on screen. Time it (5 runs: min, median, max; capture job interval 1 s + the Service's 1 s poll). Also `active = 0` removes the product.
3. **Cold start with no network.** Stop both containers, close the browser and reopen the profile: catalog and recent sales show; status *"Offline."*
4. **Record offline.** Ring up 2 sales offline: shown at once, status *"Offline. Changes pending."*, `ps_crud` holds them. Reconnect: they upload in order, the line goes away, SQL Server's `sold_at` = ring-up time, not upload time. Synced-back and not-yet-uploaded sales sort together in Recent sales.
5. **Restart while offline.** As 4, with the browser process killed (`SIGKILL`) and the profile reopened before reconnecting.
6. **Retry safety.** The curl checks in section 3.
7. **Conflict while offline.** Terminal B, offline, refunds sale `S`, and is closed. The stack comes back; terminal A (online) refunds `S`. B reopens: its upload gets the `409`, the banner says *"Refund not saved. This sale was already refunded."*, B's local refund disappears and `S` shows A's refund.
8. **Two devices.** A sale on one terminal shows on the other without any action.
9. **Screenshots** in `docs/screenshots/`: `after-register-online`, `after-offline-sale`, `after-offline-cold-start`, `after-rejected-before`, `after-rejected-banner`, `after-price-change-before`, `after-price-change-after` (and `main`'s `before-*`).
10. **Schema-change rehearsal.** Add a nullable `discount DECIMAL(10,2)` to `sale_lines` on the live system. Log what CDC, the Service, the sync config and the client schema need, and how long it took.

Also: two tabs of one profile (one terminal ID, one database, one upload queue; record any duplicate upload), and the status line with only the API stopped. The Service runs as `powersync_user` from `db/powersync.sql` only.

## Out of scope

Upload-only mode, PowerSync Cloud (the article leads with it; the repo self-hosts), a service worker or offline app shell, Safari and Firefox specifics, an ORM layer on the client, a state-management library, attachments, multiple stores, limiting synced sales to a date window (a `# Production:` comment in the sync config), production hardening.
