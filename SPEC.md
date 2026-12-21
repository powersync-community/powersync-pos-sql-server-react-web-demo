# Point-of-Sale App: SQL Server + ASP.NET Core (C#) + React Web (Vite)

## Purpose

A small **online-only** point-of-sale (POS) app:

- **Database:** SQL Server 2022 Developer edition (Docker)
- **Backend:** ASP.NET Core minimal API on .NET 10 (LTS), C#, EF Core with the SQL Server provider over the repo's own SQL schema (no EF migrations)
- **App:** React in the browser: Vite + React + TypeScript, plain `fetch` and React state, one page

A terminal (a browser at the counter) shows the store's catalog, builds a cart, and records a sale. It also lists the store's recent sales, from every terminal, and can refund one. The back office changes prices and takes products off sale with plain SQL (`sqlcmd`) against SQL Server (no admin UI).

It is deliberately a plain REST app. It has no local database and no offline support. With the API unreachable, the catalog can't load and a sale can't be recorded. A price change only shows after **Refresh**. Keep it that way: these gaps are what the PowerSync branches fix.

The app, its API contract, seed, screens and test IDs come from the shared POS app spec (the content engine's `doc/app/pos.md`); every client must work against every backend. This file is that spec mapped to this stack. It's written for a coding agent: each section ends with acceptance criteria.

### Where this goes next (context only; don't build any of it)

1. **`main` (this spec):** the online-only REST app.
2. **`powersync-backend`** (stacked on `main`): SQL Server CDC and a replication login (`db/powersync.sql`), the PowerSync Service, Sync Streams, and an idempotent `POST /api/sales`. See `SPEC_POWERSYNC_EXISTING_API.md`.
3. **`powersync-react`** (stacked on `powersync-backend`): local SQLite reads and writes through the upload queue, in the browser.

Some baseline choices exist only so those branches stay small. They're marked **(for later)**. Don't add anything else in anticipation of PowerSync.

## Repository layout

```
/
├── SPEC.md, README.md, LICENSE (CC0)
├── .env.template          # Local-development settings; copy to .env (gitignored)
├── .github/dependabot.yml # Bumps the image, NuGet and npm pins
├── docker-compose.yml     # SQL Server, the one-shot schema init, the API
├── db/init.sql            # Database, tables, indexes, seed, the API's login (sqlcmd)
├── server/                # ASP.NET Core API (PosApi), built in Docker
├── app/                   # Vite + React + TypeScript app, run with pnpm on the host
├── scripts/               # The curl checks below, as scripts
└── docs/screenshots/      # before-*.png: this app's failure modes
```

## 1. Database

### docker-compose.yml

- Compose project name `sqlserver-react-web-pos`, so it runs beside other demos.
- `sqlserver`: `mcr.microsoft.com/mssql/server:2022-CU28-GDR1-ubuntu-22.04`, `MSSQL_PID=Developer`, `platform: linux/amd64` (Microsoft publishes no arm64 image; on Apple Silicon it runs under emulation). The image sets the `sa` password from `MSSQL_SA_PASSWORD` on an empty volume. A `sqlcmd … SELECT 1` healthcheck. **No host port**: the back office uses `docker compose exec sqlserver sqlcmd …`.
- `db-init`: one-shot (the same image, for `sqlcmd`), runs `db/init.sql` as `sa` once SQL Server is healthy, passing the API's password as a `sqlcmd` variable. `db/init.sql` does nothing if the `pos` database already exists. SQL Server has no init-script folder like the MySQL and Postgres images, so a one-shot container is the usual Compose pattern.
- `server`: built from `server/`, port **8081**, starts once `db-init` has finished. Its signing key lives in a named volume (`api-keys`).
- Every password comes from `.env` (`cp .env.template .env`): `MSSQL_SA_PASSWORD` (setup and the back office only) and `POS_API_PASSWORD` (the API's login). Without one, `docker compose up` stops with "Set … in .env". Both must meet SQL Server's password policy, and a password can't contain its login's name.

### db/init.sql

Run by `sqlcmd` as `sa`. Creates the `pos_api` login (if missing), then, only if `pos` doesn't exist: the database, three tables, their indexes, the seed and the `pos_api` user (`db_datareader`, `db_datawriter`). The API never connects as `sa`.

| Table | Columns |
|---|---|
| `products` | `id UNIQUEIDENTIFIER` PK `DEFAULT NEWID()`, `sku NVARCHAR(32)` unique, `name NVARCHAR(200)`, `price DECIMAL(10,2)`, `active BIT` default 1 |
| `sales` | `id UNIQUEIDENTIFIER` PK `DEFAULT NEWID()`, `store_id UNIQUEIDENTIFIER`, `terminal_id NVARCHAR(64)`, `sold_at DATETIME2(3)` `DEFAULT SYSUTCDATETIME()`, `total DECIMAL(10,2)`, `kind NVARCHAR(10)` `CHECK (kind IN ('sale', 'refund'))`, `original_sale_id UNIQUEIDENTIFIER NULL` |
| `sale_lines` | `id UNIQUEIDENTIFIER` PK `DEFAULT NEWID()`, `sale_id`, `store_id`, `product_id` (`UNIQUEIDENTIFIER`), `qty INT`, `unit_price DECIMAL(10,2)` |

- **IDs are `UNIQUEIDENTIFIER`** with a `NEWID()` default: the database generates them, SQL Server's norm. **(for later)** The device can then supply its own IDs, and the API stores them as the same type.
- **Money is `DECIMAL(10,2)`**, never `MONEY` or `FLOAT`. **Times are `DATETIME2(3)` in UTC** (`SYSUTCDATETIME()`).
- Indexes: `products.sku` unique; `sales (store_id, sold_at)`; `sales (original_sale_id)`; `sale_lines (sale_id)`. Inline `INDEX` clauses (SQL Server 2014+).
- `store_id` is on `sale_lines` as well as `sales`: reporting by store doesn't need a join. **(for later)** It's also the partition key for sync.
- `unit_price` is copied onto the line at sale time. Changing a product's price never changes past sales.
- Seed: 8 products (`LATTE` Latte 4.50, `CAPP` Cappuccino 4.25, `ESP` Espresso 3.00, `DRIP` Drip coffee 2.75, `CROIS` Croissant 3.50, `MUFFIN` Blueberry muffin 3.25, `BAGEL` Bagel 2.95, `OJ` Orange juice 3.95) and one store, `11111111-1111-4111-8111-111111111111`. There's no stores table: the API puts every terminal in that store.
- No foreign keys: the shared spec has none, and the API is the only writer.

**Acceptance criteria**
- `cp .env.template .env && docker compose up -d --build` on an empty volume creates the three tables, the indexes and 8 active products; `db-init` exits 0. Running `docker compose up -d` again: `db-init` prints "Database pos already exists: nothing to do." and exits 0.
- `source scripts/lib.sh; sql "SELECT COUNT(*) FROM products WHERE active = 1"` prints 8.
- Without `.env`, `docker compose up` fails with "Set MSSQL_SA_PASSWORD in .env (cp .env.template .env)".

## 2. Server (`server/`)

ASP.NET Core minimal API, .NET 10, C# with nullable reference types. EF Core 10 (`Microsoft.EntityFrameworkCore.SqlServer`) over the tables in `db/init.sql`; no EF migrations. `Microsoft.AspNetCore.Authentication.JwtBearer` checks tokens; `Microsoft.IdentityModel.JsonWebTokens` (its dependency) issues them. Built in Docker (`mcr.microsoft.com/dotnet/sdk:10.0.405`, runs on `aspnet:10.0.16` as the image's non-root `app` user). JSON is snake_case (`JsonNamingPolicy.SnakeCaseLower`). Errors are `{ "error": "<message>" }`, including 401s, unreadable bodies (400) and unhandled exceptions (500). One log line per request (`Microsoft.AspNetCore.Hosting.Diagnostics` at `Information`).

Settings come from environment variables, which Compose passes from `.env`: `CONNECTION_STRING` (the `pos_api` login), `JWT_KEY_PATH`, `CORS_ORIGINS`.

Layout: `Program.cs` (services, middleware), `Auth/TokenService.cs`, `Data/PosDb.cs` (entities and the `DbContext`), `Endpoints/AuthEndpoints.cs`, `Endpoints/SalesEndpoints.cs`, `Endpoints/Dtos.cs`, `Settings.cs`.

- **Column names:** the entities are PascalCase C#; `PosDb` maps every property to its snake_case column (`StoreId` → `store_id`).
- **UTC:** EF reads `DATETIME2` as `DateTime` with `Kind = Unspecified`, which System.Text.Json writes without a `Z` (the browser would read it as local time). `PosDb` marks every `DateTime` it reads as UTC, so `sold_at` goes out as `2026-12-21T13:12:09.954Z`.
- **CORS:** the app runs on another origin (`http://localhost:5173`), so the API allows the origins in `CORS_ORIGINS` (any header, any method). `app.UseCors()` comes before authentication, so preflights and 401s carry the headers. Forced by the browser; the contract doesn't change.

### Auth

Stands in for real terminal enrollment (say so in a comment). A terminal makes up its ID and asks for a token; the server issues one without questions.

- RS256 tokens, signed with a 2048-bit RSA key generated on first start and kept in `/keys` (a named volume) as PEM. Key ID `pos-api-1`.
- Claims: `sub` = terminal ID, `store_id` (upper case, dashed: **(for later)** it's compared with the replicated `UNIQUEIDENTIFIER`, which syncs in upper case; the seed store has no hex letters, so case doesn't matter for it), `iss` = `aud` = `pos-api`, expiry 1 hour.
- `GET /.well-known/jwks.json` (anonymous) publishes the public key. **(for later)** PowerSync checks the API's own tokens against it, so auth doesn't change.
- Every other route except the token route needs `Authorization: Bearer <token>`, else `401`.

### API

| Method & path | Request | Response |
|---|---|---|
| `POST /api/auth/token` | `{ "terminal_id": "…" }` | `200 { "token", "expires_at", "store_id" }`. `400` if `terminal_id` is missing or over 64 characters |
| `GET /.well-known/jwks.json` | | `200` JWKS |
| `GET /api/products` | | `200 [{ id, sku, name, price }]`, active products by name |
| `GET /api/sales` | | `200 [{ id, terminal_id, sold_at, total, kind, original_sale_id, items, refunded }]`: the store's 20 most recent sales and refunds, newest first (one LINQ query: `items` = sum of line quantities, `refunded` = a refund points at it) |
| `POST /api/sales` | `{ "kind": "sale" \| "refund", "total", "original_sale_id", "lines": [{ product_id, qty, unit_price }] }` | `201 { "id" }`. Rules below |

IDs go out as dashed lower-case strings (System.Text.Json's `Guid` format), money as JSON numbers (`decimal`, so `9.00` stays exact), `sold_at` as ISO-8601 UTC with milliseconds and `Z`. Money comes in as JSON numbers, read straight into `decimal` (no `double` on the way).

`POST /api/sales`, in one transaction (`Database.BeginTransactionAsync()`):

1. The ID and `sold_at` from the database (`NEWID()`, `SYSUTCDATETIME()`: EF leaves them out of the `INSERT` and reads them back), the store and terminal from the token. `kind` other than `sale`/`refund`: `400`.
2. **A sale is always accepted.** The money has changed hands.
3. **A refund** must name a sale in the same store (`404 "Sale not found."`), read with `SELECT * FROM sales WITH (UPDLOCK, HOLDLOCK) WHERE id = @original AND store_id = @store` (raw SQL through `FromSql`: SQL Server's `SELECT … FOR UPDATE`). The update lock is held until commit, so two refunds of the same sale queue up there. If that sale already has a refund: `409 { "error": "This sale was already refunded." }`. A refund has no lines.
4. Insert the sale and its lines (one `SaveChangesAsync`), commit, and return `201`.

The refund rule must survive both branches. It's the article's example of a business rule that stays on the server.

**Acceptance criteria** (`scripts/contract-check.sh`)

```bash
API=localhost:8081
TOKEN=$(curl -s $API/api/auth/token -H 'content-type: application/json' -d '{"terminal_id":"t1"}' | jq -r .token)
AUTH="Authorization: Bearer $TOKEN"
curl -s -o /dev/null -w '%{http_code}\n' $API/api/products                         # 401
curl -s $API/.well-known/jwks.json | jq -r '.keys[0].kid'                           # pos-api-1
curl -s $API/api/products -H "$AUTH" | jq length                                    # 8
P=$(curl -s $API/api/products -H "$AUTH" | jq -r '.[0].id')
SALE=$(curl -s $API/api/sales -H "$AUTH" -H 'content-type: application/json' \
  -d "{\"kind\":\"sale\",\"total\":9.0,\"lines\":[{\"product_id\":\"$P\",\"qty\":2,\"unit_price\":4.5}]}" | jq -r .id)
curl -s $API/api/sales -H "$AUTH" | jq -c '.[0] | {items, total, refunded}'        # {"items":2,"total":9.00,"refunded":false}
refund() { curl -s -o /dev/null -w '%{http_code}\n' $API/api/sales -H "$AUTH" -H 'content-type: application/json' \
  -d "{\"kind\":\"refund\",\"total\":9.0,\"original_sale_id\":\"$SALE\",\"lines\":[]}"; }
refund                                                                               # 201
refund                                                                               # 409
```

- The token header has `"alg":"RS256","kid":"pos-api-1"`; the payload has `sub`, `store_id`, `iss` and `aud` = `pos-api`.
- Restarting the server keeps the key: old tokens still work.
- Five concurrent refunds of one sale: one `201`, four `409`, one refund row.
- A refund of an unknown sale: `404`. A body that isn't valid JSON, or `"total":"nine"`: `400` with the error shape.
- In `sqlcmd`, a stored sale has `UNIQUEIDENTIFIER` IDs, `total` `8.85` for 3 × 2.95 (exact), and `sold_at` the server's UTC time.
- A CORS preflight from `http://localhost:5173` gets `Access-Control-Allow-Origin: http://localhost:5173`; so does a `401`.

## 3. App (`app/`)

Vite 8 + React 19 + TypeScript 7, from Vite's `react-ts` template (minus its linter). Plain `fetch` and `useState`/`useEffect`, no state or data-fetching library, no UI library: one page, plain CSS. pnpm 10 via Corepack (`packageManager` in `package.json`), with a committed lockfile, `minimumReleaseAge` of 7 days and no dependency install scripts (`pnpm-workspace.yaml`). Run on the host (`pnpm dev`, port 5173), not in Docker.

- `API_URL = 'http://localhost:8081'`, one constant in `src/api.ts`. The browser is on the same computer as Compose.
- **Identity:** on first launch, make up a terminal ID (`terminal-` + 4 hex characters), keep it in `localStorage`. Fetch a token on first use, keep it in memory, and on `401` fetch a new one and retry once. Every API call is in one class, `Api` (`src/api.ts`, exported as the `api` singleton), with a 10 s timeout per request (`AbortSignal.timeout`). **(for later)** The upload code calls it.
- Two tabs of one browser profile share `localStorage`, so they're the same terminal. A second terminal is a second browser profile.

### The page

- **Header:** "Register", the terminal ID, and a **Refresh** button.
- **Banner** (dismissable): errors, see below.
- **Catalog:** each active product with its price. Clicking one adds it to the cart.
- **Cart:** the lines, the total, **Charge $X** and **Clear**. Charge records the sale with each line's current price. Cart arithmetic is in integer cents (`Math.round(price * 100)`), so the total is exact; the request sends dollars (`cents / 100`).
- **Recent sales:** the store's sales and refunds from every terminal: time, terminal, item count and total. A sale that isn't refunded has a **Refund** button.
- Responsive: one column on a narrow window, catalog and recent sales side by side on a wide one.
- Loads on start, after each write, and on Refresh. **No polling**: a back-office price change only shows after Refresh. That's the baseline's pain point, so don't fix it.
- Test IDs as `data-testid`: `product-<sku>`, `cart`, `charge`, `clear`, `refresh`, `sale-<first 8 of id>`, `refund-<first 8 of id>`, `banner`. The ID part is lower case: **(for later)** the API returns lower-case IDs, the PowerSync branch's IDs are upper case, and the tests use the same selector on both.

### Errors and offline (deliberate baseline behavior)

- No network, a timeout or a 5xx: banner *"Couldn't reach the server. Check your connection and try again."* **Keep the cart**, so the cashier can press Charge again. Nothing is queued or retried.
- A 4xx: the banner shows the server's `error` text (e.g. *"This sale was already refunded."*), then the page reloads its data.
- With the API stopped, opening the page shows the banner and an empty catalog.
- No service worker: "offline" here means the API (and later the PowerSync Service) is unreachable; the page itself is still served by Vite.

**Acceptance criteria** (Chromium via Playwright, stack running, `cd app && pnpm install --frozen-lockfile && pnpm dev`; `pnpm build` also passes)
- First launch shows 8 products and the terminal ID.
- Add 2 Lattes and a Croissant, Charge: the cart clears and the sale shows at the top of Recent sales with 3 items.
- Refund it: it shows as refunded, with the refund above it.
- Change a price with `sqlcmd`: the page shows the old price until Refresh.
- Two browser profiles: a sale on one shows on the other after Refresh. Refunding the same sale on both: the second gets the 409 banner.
- Stop the server, Charge: the banner appears and the cart stays. Start it, Charge again: it works.

## 4. README.md

Short: prerequisites (Docker, Node.js 20+ with Corepack), `cp .env.template .env`, `docker compose up -d --build`, `cd app && pnpm install --frozen-lockfile && pnpm dev`, back-office `sqlcmd` examples.

## Out of scope (deliberately)

- Offline support of any kind: local database, cache, service worker, outbox, retries, polling.
- Client-generated IDs and device timestamps.
- Real enrollment and sign-in, more than one store, a stores table, staff accounts, tax, discounts, payments, receipts, partial refunds.
- An admin UI. `sqlcmd` is the back office.
- Tests, CI, linting, production configuration (HTTPS, secrets, key rotation, a production build served by a web server).
- Any SQL Server feature beyond plain tables and indexes (CDC comes with PowerSync).
