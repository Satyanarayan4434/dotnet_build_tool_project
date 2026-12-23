# BeanLedger — 3-Tier .NET 10 Cafe Stock Management (MongoDB)

A pure **.NET 10** 3-tier fullstack web application for managing cafe inventory with **MongoDB 8**, ready to practice **MSBuild / `dotnet`**, **Docker Compose**, **Kubernetes (Kustomize)**, and **GitHub Actions CI/CD**.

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

## Health & Probe Endpoints

Both `CafeStock.Api` and `CafeStock.Web` separate liveness from readiness for safe Docker/K8s probes:

| Endpoint | Behavior | Use |
| --- | --- | --- |
| `GET /health/live` | Always `200` while process responds (no downstream I/O) | K8s `startupProbe` / `livenessProbe` |
| `GET /health/ready` (alias `/health`) | `200` when MongoDB (API) or API (Web) is reachable, else `503` | K8s `readinessProbe` / Compose healthcheck |
| `dotnet <App>.dll --healthcheck [url]` | Exits `0` on `2xx`, `1` otherwise (defaults to `:8080/health/ready`) | Distroless/curl-free container healthcheck |

## Build Tool Commands

```powershell
# Windows (PowerShell)
.\build.ps1                # restore -> build -> test -> publish to artifacts/{api,web}
.\build.ps1 -Target build  # restore | build | test | publish | clean | all
```

```bash
# Linux / macOS (Make)
make all        # restore -> build -> test -> publish to artifacts/{api,web}
make test       # run unit, API, and 3-tier Web tests (Mongo2Go)
make docker-up  # build & start db, api, web in Docker Compose
```

## Practice Docker Compose

```bash
cp .env.example .env   # optional; defaults work out of the box
docker compose up --build -d --wait
```

- Web (Razor Pages): `http://localhost:3000`
- API (loopback-only): `http://127.0.0.1:5080/health/ready`
- MongoDB 8 (loopback-only, authenticated): `127.0.0.1:27017`

## Practice Kubernetes (`k8s/` + Kustomize)

Manifests include `Namespace`, `ConfigMap`, `Secret` (placeholder — override in real clusters), `StatefulSet` + PVC for MongoDB, non-root `readOnlyRootFilesystem` `Deployments` for `api` (2 replicas) and `web` (1 replica), `Services`, `HPA`, and `Ingress`.

```bash
# Validate rendered manifests without a cluster
kubectl kustomize k8s/

# Deploy to local kind / minikube / Docker Desktop Kubernetes
kubectl apply -k k8s/
kubectl -n cafestock rollout status statefulset/mongo
kubectl -n cafestock rollout status deployment/api
kubectl -n cafestock rollout status deployment/web

# Access Web without an Ingress controller
kubectl -n cafestock port-forward svc/web 3000:80

# Practice rolling update & rollback
kubectl -n cafestock set image deployment/api api=ghcr.io/satyanarayan4434/cafestock-api:sha-<7chars>
kubectl -n cafestock rollout undo deployment/api

# Clean up
kubectl delete -k k8s/
```

## Practice CI/CD (GitHub Actions)

- **[ci.yml](.github/workflows/ci.yml)** (runs on push/PR to `main` and `v*` tags):
  1. `build-and-test`: NuGet cache, `Release` build (`TreatWarningsAsErrors`), full test suite (`Mongo2Go`), publishes `artifacts/{api,web}`.
  2. `validate-devops`: `docker compose config --quiet` + `kubectl kustomize k8s/` + `kubeconform -strict`.
  3. `docker-smoke-and-push`: live `docker compose up --build -d --wait` smoke test, then pushes `:sha-<7chars>` and `:latest` to GHCR on `push`.
- **[cd.yml](.github/workflows/cd.yml)** (manual `workflow_dispatch` to `staging` or `production`):
  - Add secret `KUBE_CONFIG_DATA` (base64-encoded kubeconfig) to the target GitHub Environment, then trigger **CD Deploy to Kubernetes** with any pushed image tag.

## Run Locally Without Docker

Start MongoDB on `mongodb://localhost:27017`, then:

```powershell
dotnet run --project src/CafeStock.Api   # :5080 (auto-seeds 10 items in Development)
dotnet run --project src/CafeStock.Web   # :5000 (connects to :5080)
```

## Tests (`tests/CafeStock.Tests`)

- `StockServiceUnitTests`: validation rules, status tiers, SKU/catalog checks.
- `StockApiIntegrationTests`: real MongoDB 8.0 (`Mongo2Go`), `/health/live`, `/health/ready`, seeding, CRUD, duplicate SKU `409`, regex escaping, `Decimal128`, concurrent stock-out guard.
- `WebPagesIntegrationTests`: real `Mongo2Go` → live `CafeStock.Api.dll` → `CafeStock.Web` Razor Pages, `/health/live` & `/health/ready`, `--healthcheck` exit codes, `DataProtection:KeysPath`, antiforgery POST flows, inline `409` errors, movements, delete.

## Configuration

| Variable | Project | Default | Purpose |
| --- | --- | --- | --- |
| `MongoDb__ConnectionString` | API | `mongodb://localhost:27017` | MongoDB connection URI |
| `MongoDb__DatabaseName` | API | `cafestock` | Target database |
| `MongoDb__SeedIfEmpty` | API | `false` (`true` in Dev/Compose/K8s) | Seed 10 sample items if empty |
| `Api__BaseUrl` | Web | `http://localhost:5080` | Tier 2 API base URL |
| `DataProtection__KeysPath` | Web | *(framework default)* | Directory for persisted antiforgery/TempData keys (`/keys` in K8s) |
