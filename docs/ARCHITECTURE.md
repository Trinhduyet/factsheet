# Architecture

Factsheet is a single deployable ASP.NET Core 10 application. Business services live in-process; there are no separate service deployments. `ClientApp` is a React + TypeScript SPA built by Vite, styled with Tailwind CSS 4 and local shadcn/ui components. ASP.NET Core serves its compiled files and the four management routes.

Company records are JSON files managed by the company service. `IFileStorage` is the small filesystem boundary; the container uses `/data`, with one workspace at `/data/companies/{CompanyCode}`. Docker Compose mounts the persistent named volume `factsheet_data` there. Company codes are uppercase, unique without regard to input casing, 1–32 ASCII letters/digits with optional single hyphens, and the registry limit is 600.

Management routes are `/companies`, `/designer/{companyCode}`, `/data/{companyCode}`, `/settings/{companyCode}`, and `/site-widget/{companyCode}`. Site Widget is a separate CMS page for the stable published iframe URL and embed snippet. `/health` is the container health endpoint; `/api/companies` provides company CRUD.

Market data is an in-process capability. A typed `IHttpClientFactory` client calls Euroland GraphQL; operation documents are embedded from separate `.graphql` files. CompanyCode resolution uses the existing Share Graph configuration endpoint; ambiguous results require a manually supplied and GraphQL-validated `InstrumentId`. Each mapping stays inside that company's workspace. Full field and verification contracts are in `docs/GRAPHQL.md`.

The public runtime uses in-process Scriban, a closed `DataSourceRegistry`, and a sanitizer. Draft files (`template.scriban`, `style.css`, `bindings.json`, `charts.json`) are stored in each company workspace. One atomic `published.json` manifest selects immutable design and dataset versions for that company. `/embed/{CompanyCode}/{language}` renders one manifest selection as sanitized HTML with validated CSS and trusted vanilla JavaScript. See [Publishing and rollback](PUBLISHING.md).

The registry exposes only `company.profile`, `company.content`, `market.quote`, `market.history`, and `financial.datasets`. Scriban receives projected JSON values and runs with timeout, loop, recursion, string, and output bounds. The management API and `/preview/{CompanyCode}` require a session with company access. Public iframe ancestors are configured as exact origins in `FactsheetRuntime:AllowedParentOrigins`. See [Management access](MANAGEMENT-AUTH.md).

Charts use a generic `data-chart` runtime and a self-hosted Highcharts script at `FactsheetRuntime:HighchartsScriptPath` (default `/vendor/highcharts/highcharts.js`). The fixed route reads `assets/highcharts.js` through `IFileStorage` from the configured data root, which is `/data` in Compose. Keep the approved license and asset outside the source package. If the file is absent, factsheet data and tables still render and chart placeholders explain that the chart runtime is unavailable.


The React designer keeps one persisted chat history per CompanyCode and sends screenshot bytes only with the current request. Monaco is loaded locally on demand. Source edits and AI saves create bounded immutable checkpoints; history compares snapshots and restoration writes a new checkpoint. Excel Data remains a separate route, and designer data inspection is schema-only.

Excel Data converts an uploaded workbook into a bounded JSON document for review. The workbook is processed within the company-authorized request. Draft save, immutable version creation and release selection use the existing dataset service. See [Dataset workflow](DATASETS.md).

The custom design agent is an in-process capability using a typed `IHttpClientFactory` client for OpenRouter only. Server environment variables `OPENROUTER_API_KEY` and `OPENROUTER_MODEL` configure it. A bounded SSE loop can inspect, edit, validate and render a working design, then save the four draft presentation files. Tool scope is fixed by the authorized route CompanyCode. Dataset tools return schemas without financial values. Approvals are performed through the management UI, and public rendering has no agent dependency. See [AI harness](AI-HARNESS.md) for model requirements, limits and failure behavior.

The visual designer uses a same-origin, session-scoped `factsheet.editor.v1` postMessage bridge in authorized draft previews. Its structure API and source edits require company authorization and a current SHA-256 draft revision; direct transformations use stable source `data-fs-id` markers and validated CSS/chart files. Runtime-generated element IDs remain read-only. See [Visual editor](VISUAL-EDITOR.md) for message validation, supported edits, fallbacks, and self-hosted Highcharts asset staging.

Puck, Liquid, Redis, Kubernetes, Azure hosting/storage, and unnecessary microservices are excluded.

Compose runs one application container with one named data volume. Run one writer per volume because publication locks are process local. [PoC validation](PHASE08-VALIDATION.md) covers deployment checks and backup and recovery.
