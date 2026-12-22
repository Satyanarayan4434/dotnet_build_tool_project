# BeanLedger — Cafe Stock Management (3-Tier .NET 10 + React + MongoDB)

A minimal 3-tier fullstack web application for managing cafe inventory, built to practice builds, testing, packaging, and deployment with standard build tools (`MSBuild`/`dotnet`, `npm`/`Vite`, `Docker Compose`, and `GitHub Actions`).

## Architecture

```
[ Browser ]
    │
    ▼
[ Tier 1: Web ]  React 19 + Vite 8 (served by Nginx in Docker; proxies /api & /health)
    │
    ▼
[ Tier 2: API ]  ASP.NET Core 10 Minimal API (CafeStock.Api)
    │
    ▼
[ Tier 3: DB  ]  MongoDB 8 (stock_items + stock_movements)
```

See [dotnet_project_architecture.txt](dotnet_project_architecture.txt) for the full folder breakdown.

## API Endpoints

| Method | Path | Purpose |
| --- | --- | --- |
| `GET` | `/health` | MongoDB ping health check (`200` / `503`) |
| `GET` | `/api/items?search=&category=&status=` | List & filter stock items |
| `GET` | `/api/items/summary` | KPI totals (items, low/out counts, value) |
| `GET` | `/api/items/{id}` | Fetch one item |
| `POST` | `/api/items` | Create item (unique SKU, optional opening stock movement) |
| `PUT` | `/api/items/{id}` | Update item metadata (name, category, unit, reorder level, price, supplier) |
| `POST` | `/api/items/{id}/adjust` | Atomic `in`, `out`, or `set` quantity adjustment with audit log |
| `DELETE` | `/api/items/{id}` | Delete item (keeps historical movement logs) |
| `GET` | `/api/movements?itemId=&limit=50` | Recent stock movement history |

## Build Tool Commands

### Windows (PowerShell)
```powershell
.\build.ps1                # restore -> build -> test -> publish to artifacts/
.\build.ps1 -Target build  # individual target: restore | build | test | publish | clean
```

### Linux / macOS (Make)
```bash
make all        # restore -> build -> test -> publish to artifacts/
make test       # run .NET (Mongo2Go) + frontend tests
make docker-up  # build and start all 3 tiers in Docker Compose
```

## Run with Docker Compose

```bash
cp .env.example .env   # optional; defaults work out of the box
docker compose up --build -d
```

Open `http://localhost:3000`.

- Web (Nginx): `http://localhost:3000`
- API: `http://localhost:5080` (`http://localhost:5080/health`)
- MongoDB: `localhost:27017`

## Run Locally Without Docker

Start a MongoDB instance on `mongodb://localhost:27017`, then:

```powershell
# Terminal 1 — Tier 2 API (auto-seeds 10 sample cafe items when empty in Development)
dotnet run --project src/CafeStock.Api

# Terminal 2 — Tier 1 Web (proxies /api and /health to http://localhost:5080)
npm --prefix src/web install
npm --prefix src/web run dev
```

Open `http://localhost:5173`.

## Tests

- **.NET (`tests/CafeStock.Tests`)**: xUnit unit tests for validation/business logic + full HTTP integration tests via `WebApplicationFactory<Program>` backed by an isolated real **MongoDB 8.0** process via `Mongo2Go` (no Docker or local MongoDB install required).
- **Web (`src/web/src/helpers.test.js`)**: Node built-in `node:test` checks for formatting and stock-adjustment preview helpers.

```powershell
dotnet test CafeStock.sln -c Release
npm --prefix src/web test
```

## Configuration

Settings can be overridden via environment variables (double underscore `__` for nested keys):

| Variable | Default | Description |
| --- | --- | --- |
| `MongoDb__ConnectionString` | `mongodb://localhost:27017` | MongoDB connection string |
| `MongoDb__DatabaseName` | `cafestock` | Target database name |
| `MongoDb__SeedIfEmpty` | `false` (`true` in Dev/Compose) | Seed 10 sample cafe items if empty |
| `Cors__AllowedOrigins__0` | *(none; Vite ports in Dev)* | Allowed CORS origin when not same-origin proxied |
