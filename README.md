# BeanLedger — .NET 10 Cafe Stock Management (MongoDB)

A clean, production-structured **.NET 10** web app for cafe stock management with **MongoDB 8**. Run the **entire app (UI + REST API + MongoDB)** from the project root with standard `dotnet` commands — and deploy the exact same app with **Docker Compose**, **Kubernetes (Kustomize)**, and **GitHub Actions CI/CD**.

## Quick Start (Project Root — One Command)

```powershell
dotnet restore
dotnet build
dotnet run
```

Open `http://localhost:5000`.

- No separate Frontend, Backend, or DB terminals needed in local Development.
- If nothing is listening on `localhost:27017`, `BeanLedger` automatically starts an embedded **MongoDB 8.0** instance (`Mongo2Go`), persists data in `.data/mongo`, and seeds 10 sample cafe items on first run.
- To publish a single deployable bundle:

```powershell
dotnet publish -c Release -o artifacts/app
```

## Project Structure

```
BeanLedger.csproj                  # Single runnable ASP.NET Core 10 host (root)
├── Program.cs                     # DI, embedded DB dev fallback, health, security headers
├── Endpoints/StockEndpoints.cs    # REST API (/api/items, /api/movements, /health/*)
├── Pages/                         # Razor Pages UI (PRG forms + antiforgery)
├── Services/                      # EmbeddedMongoBootstrap + UiFormatters
├── wwwroot/                       # CSS + tiny progressive-enhancement JS
├── src/CafeStock.Data/            # Layered class library (Models, MongoStockRepository, StockService)
├── tests/CafeStock.Tests/         # Unit + full-stack integration tests (Mongo2Go)
├── Dockerfile                     # Single non-root multi-stage container image
├── docker-compose.yml             # Authenticated MongoDB 8 + BeanLedger app
├── k8s/                           # Kustomize manifests (StatefulSet, Deployment, HPA, Ingress)
└── .github/workflows/             # ci.yml (CI + GHCR) & cd.yml (manual K8s rollout)
```

See [dotnet_project_architecture.txt](dotnet_project_architecture.txt) for details.

## Endpoints

| Method | Path | Purpose |
| --- | --- | --- |
| `GET` | `/` | Razor Pages Cafe Stock Management UI |
| `GET` | `/health/live` | Liveness probe (process alive, no DB I/O) |
| `GET` | `/health/ready` (alias `/health`) | Readiness probe (MongoDB ping: `200` / `503`) |
| `GET` | `/api/items?search=&category=&status=` | List & filter stock items |
| `GET` | `/api/items/summary` | KPI totals (items, in/low/out counts, value) |
| `GET` | `/api/items/{id}` | Fetch one item |
| `POST` | `/api/items` | Create item (unique SKU + opening movement) |
| `PUT` | `/api/items/{id}` | Update item metadata |
| `POST` | `/api/items/{id}/adjust` | Atomic `in` / `out` / `set` stock adjustment + audit log |
| `DELETE` | `/api/items/{id}` | Delete item (retains historical movements) |
| `GET` | `/api/movements?itemId=&limit=50` | Recent stock movement history |

## Tests & Build Scripts

```powershell
dotnet test tests/CafeStock.Tests/CafeStock.Tests.csproj -c Release
.\build.ps1                # restore -> build -> test -> publish to artifacts/app
```

```bash
make all        # restore -> build -> test -> publish to artifacts/app
make docker-up  # build & start db + app with healthchecks
```

## Deploy with Docker Compose

```bash
cp .env.example .env   # optional; defaults work out of the box
docker compose up --build -d --wait
```

- App (UI + API): `http://localhost:3000`
- MongoDB 8 (loopback-only, authenticated): `127.0.0.1:27017`

## Deploy with Kubernetes (`k8s/` + Kustomize)

```bash
kubectl kustomize k8s/
kubectl apply -k k8s/
kubectl -n cafestock rollout status statefulset/mongo
kubectl -n cafestock rollout status deployment/app
kubectl -n cafestock port-forward svc/app 3000:80
```

## CI/CD (GitHub Actions)

- **[ci.yml](.github/workflows/ci.yml)**: root `restore` → `build` → `test` → `publish` artifact upload, `docker compose config` + `kubectl kustomize` + `kubeconform -strict`, live Compose smoke test, and lowercase GHCR push (`ghcr.io/<owner>/beanledger`) on `push` to `main` / `v*`.
- **[cd.yml](.github/workflows/cd.yml)**: manual `workflow_dispatch` rollout to `staging` / `production` using secret `KUBE_CONFIG_DATA`.

## Configuration

| Variable | Default | Purpose |
| --- | --- | --- |
| `MongoDb__ConnectionString` | `mongodb://localhost:27017` | MongoDB URI |
| `MongoDb__DatabaseName` | `cafestock` | Target database |
| `MongoDb__SeedIfEmpty` | `false` (`true` in Dev/Compose/K8s) | Seed 10 sample cafe items when empty |
| `MongoDb__UseEmbeddedFallback` | `false` (`true` in Dev) | Auto-start embedded MongoDB 8 when no local DB listens |
| `MongoDb__EmbeddedDataDirectory` | `.data/mongo` | Persistent data folder for embedded dev MongoDB |
| `DataProtection__KeysPath` | *(framework default)* | Persisted key folder for antiforgery cookies (`/keys` in K8s) |
