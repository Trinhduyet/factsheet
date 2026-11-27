# Factsheet

Factsheet builds and publishes financial websites for up to 600 companies. One ASP.NET Core application serves the management SPA, company APIs and public Scriban iframe.

## Start locally

Requirements: .NET 10 SDK, Node.js 22.12+, and Yarn 4.9.2 (Corepack can provide Yarn).

Build the UI and server:

```powershell
Set-Location ClientApp
yarn install --frozen-lockfile
yarn typecheck
yarn lint
yarn build
Set-Location ..
dotnet build Factsheet.sln
dotnet test Factsheet.sln
```

Configure a local account using [Management access](docs/MANAGEMENT-AUTH.md). For local HTTP only, set `ManagementAuth__AllowInsecureLoopback=true` with the Development launch profile. Start ASP.NET Core on port 5080 and Vite on port 5173 in two terminals:

```powershell
dotnet run --project src/Factsheet.Web
```

```powershell
Set-Location ClientApp
yarn dev
```

Vite proxies the APIs, preview, embed and runtime assets to ASP.NET Core. In production ASP.NET Core serves the compiled SPA from `wwwroot`.

To run the browser suite after building, run `yarn playwright install chromium --only-shell` and `yarn test:e2e` in `ClientApp`. The suite starts an isolated app and uses explicitly labeled demonstration data. See [PoC validation](docs/PHASE08-VALIDATION.md) for checks and provider status.

## Run with Docker Compose

```powershell
docker compose config --quiet
docker compose build
docker compose up -d
docker compose ps
Invoke-RestMethod http://localhost:8080/health
```

Use Docker Compose 2.24 or later. Copy `.env.example` to `.env` as needed and set the account and provider values outside source control. The app is bound to loopback on host port 8080 by default. Management in production requires HTTPS with the configured origin. The public iframe and health endpoint work without AI configuration. See [Backup and recovery](docs/PHASE08-VALIDATION.md#backup-and-recovery) for the named volume at `/data`.

## Management routes and API

- `/companies` — create, list, edit, and delete company workspaces.
- `/designer/{companyCode}` — full-screen visual inspector, responsive Scriban draft preview, Monaco source editor, company-scoped Chat/Build with optional selected-element context, checkpoint diff/restore, save and publish.
- `/data/{companyCode}` — import an Excel workbook, review the JSON draft, then create and select an immutable dataset version.
- `/settings/{companyCode}` — company-scoped market-data mapping and GraphQL market inspection.
- `/embed/{companyCode}/{language}` — stable public iframe for the active release.
- `/preview/{companyCode}` — renders the current Scriban draft for the management preview iframe.
- `/api/ai/design/{companyCode}/stream` — company-scoped OpenRouter design session using SSE; saves validated drafts only and never publishes.
- `/health` — application health check.
- `/api/companies` — company CRUD API.
- `/api/market/resolve` and `/api/market/{companyCode}/details`, `/quote`, `/history` — resolve configured instruments, then read normalized GraphQL market data. Ambiguous configuration supports manual InstrumentId entry.
- `/api/designs/{companyCode}` and `/publish` — save, validate, and publish a design.
- `/api/designs/{companyCode}/structure` and `/visual-edit` — inspect the rendered draft tree and persist revision-checked visual edits.
- `/api/datasets/{companyCode}/{datasetCode}` — import, validate and publish independent financial versions. See [Dataset workflow](docs/DATASETS.md).

See [docs/GRAPHQL.md](docs/GRAPHQL.md) for query source, the `s` investigation, response contracts, history limits, and mock/live test commands. Share count remains null until the requested ShareDetail CURL is supplied.

See [docs/SCRIBAN-RUNTIME.md](docs/SCRIBAN-RUNTIME.md) and [Visual editor](docs/VISUAL-EDITOR.md) for the safe data registry, preview trust boundary, inspector protocol, source editing limits, and self-hosted Highcharts asset staging. Vendor assets remain outside the repository. Without a staged asset, charts show an explicit unavailable message while factsheet content and tables still render.

See [docs/AI-HARNESS.md](docs/AI-HARNESS.md) for OpenRouter configuration, model capability checks, AI tool boundaries, request limits, SSE events, and mock/live verification. Configure `OPENROUTER_API_KEY` and `OPENROUTER_MODEL` only in the server environment; the designer handles missing configuration gracefully.

Company codes are normalized to uppercase and must be 1–32 ASCII letters or digits, optionally joined by single hyphens. Company codes cannot be changed after creation. Deleting a company removes its complete workspace directory.

Set up company-scoped accounts before opening the management UI. See [Management access](docs/MANAGEMENT-AUTH.md) for login and HTTPS, and [Publishing and rollback](docs/PUBLISHING.md) for the approval workflow and iframe configuration.

