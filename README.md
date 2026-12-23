# BeanLedger — 3-Tier .NET 10 Cafe Stock Management (MongoDB)

A pure **.NET 10** 3-tier fullstack web application for managing cafe inventory with **MongoDB 8**, built to practice builds, packaging, testing, and deployment using MSBuild / `dotnet`, Central Package Management, `build.ps1`, `Makefile`, Docker Compose, and GitHub Actions.

## Architecture

```
[ Browser ]
    │
    ▼
[ Tier 1: CafeStock.Web ]   ASP.NET Core 10 Razor Pages (zero MongoDB dependency)
    │ HTTP / JSON (Api__BaseUrl)
    ▼
[ Tier 2: CafeStock.Api ]   ASP.NET Core 10 Minimal API
    │ ProjectReference
    ▼
[ Tier 3: CafeStock.Data ]  Class Library (MongoDB.Driver, atomic $inc, audit log)
    │
    ▼
[ MongoDB 8 ]               stock_items + stock_movements
```

See [dotnet_project_architecture.txt](dotnet_project_architecture.txt) for the full breakdown.

## API Endpoints (`CafeStock.Api`)

| Method | Path | Purpose |
| --- | --- | --- |
| `GET` | `/health` | MongoDB ping health check (`200` / `503`) |
| `GET` | `/api/items?search=&category=&status=` | List & filter stock items |
| `GET` | `/api/items/summary` | KPI totals (items, in/low/out counts, value) |
| `GET` | `/api/items/{id}` | Fetch one item |
| `POST` | `/api/items` | Create item (unique SKU + opening movement) |
| `PUT` | `/api/items/{id}` | Update item metadata (name, category, unit, reorder level, price, supplier) |
| `POST` | `/api/items/{id}/adjust` | Atomic `in`, `out`, or `set` quantity adjustment with movement log |
| `DELETE` | `/api/items/{id}` | Delete item (retains historical movement logs) |
| `GET` | `/api/movements?itemId=&limit=50` | Recent stock movement history |

## Build Tool Commands

### Windows (PowerShell)
```powershell
.\build.ps1                # restore -> build -> test -> publish to artifacts/{api,web}
.\build.ps1 -Target build  # target: restore | build | test | publish | clean | all
```

### Linux / macOS (Make)
```bash
make all        # restore -> build -> test -> publish to artifacts/{api,web}
make test       # run unit, API, and 3-tier Web tests (Mongo2Go)
make docker-up  # build & start db, api, web in Docker Compose
```

## Run with Docker Compose

```bash
cp .env.example .env   # optional; defaults work out of the box
docker compose up --build -d
```

- Web (Razor Pages): `http://localhost:3000`
- API (Minimal API): `http://localhost:5080` (`http://localhost:5080/health`)
- MongoDB 8: `localhost:27017`

## Run Locally Without Docker

Start MongoDB on `mongodb://localhost:27017`, then:

```powershell
# Terminal 1 — Tier 2 API (auto-seeds 10 sample cafe items in Development)
dotnet run --project src/CafeStock.Api

# Terminal 2 — Tier 1 Web (connects to http://localhost:5080)
dotnet run --project src/CafeStock.Web
```

Open `http://localhost:5000`.

## Tests (`tests/CafeStock.Tests`)

- **Unit tests** (`StockServiceUnitTests`): validation rules, status boundaries, SKU/catalog checks.
- **API + MongoDB integration tests** (`StockApiIntegrationTests`): `WebApplicationFactory<ApiMarker>` backed by real **MongoDB 8.0** via `Mongo2Go` (zero external installs required).
- **Full 3-tier Web tests** (`WebPagesIntegrationTests`): real `Mongo2Go` → live `CafeStock.Api` HTTP server → `CafeStock.Web` Razor Pages `WebApplicationFactory<WebMarker>`, testing SSR rendering, filters, antiforgery POST forms, `409` error handling, adjustments, movements, and deletion.

```powershell
dotnet test CafeStock.sln -c Release
```

## Configuration

| Variable | Project | Default | Purpose |
| --- | --- | --- | --- |
| `MongoDb__ConnectionString` | API | `mongodb://localhost:27017` | MongoDB connection URI |
| `MongoDb__DatabaseName` | API | `cafestock` | Target database |
| `MongoDb__SeedIfEmpty` | API | `false` (`true` in Dev/Compose) | Seed 10 sample items if empty |
| `Api__BaseUrl` | Web | `http://localhost:5080` | Tier 2 API base URL |
