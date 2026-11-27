# Repository guidance

- Implement the product as one deployable ASP.NET Core application. Keep business capabilities as in-process services; do not add microservices or extra projects without a phase requirement.
- `src/Factsheet.Web` owns APIs, management SPA hosting, and company workspace coordination. `ClientApp` is React + TypeScript + Vite using Yarn and shadcn/ui-style local components.
- Company workspaces are stored through `IFileStorage` under the configured data root at `companies/{CompanyCode}`. Validate and normalize codes before constructing paths.
- The container data root is `/data`; preserve the named Compose volume and port 8080.
- Future integrations are constrained to OpenRouter for AI, Scriban for public templates, GraphQL for market data, Excel-to-JSON ingestion, and static HTML/CSS/vanilla JavaScript public factsheets. Do not introduce Puck, Liquid, Redis, Kubernetes, Azure storage/services, or external builder products.
- Implement only the active roadmap phase. Keep credentials out of source and examples.
- Follow `.agents/skills/factsheet-architecture/SKILL.md` for architecture changes and `.agents/skills/docker-validation/SKILL.md` for container changes.
- Follow `.agents/skills/graphql-market-data/SKILL.md` for Euroland GraphQL operations, per-company instrument mappings, and market-data tests.
- Follow `.agents/skills/scriban-runtime/SKILL.md` for public template rendering, data bindings, sanitization, charts, and preview/publish routes.
- Follow `.agents/skills/openrouter-design-agent/SKILL.md` for OpenRouter configuration, model capability checks, scoped AI tools, streaming, and draft-only saves.
- Follow `.agents/skills/factsheet-designer/SKILL.md` for the React AI designer, Monaco workspace, company-scoped chat/checkpoints, and live iframe preview.
- Follow [Visual editor](docs/VISUAL-EDITOR.md) for the authorized inspector bridge, preview protocol, source-aware edits, and self-hosted chart asset staging.
- Follow [Dataset workflow](docs/DATASETS.md) for workbook parsing limits and draft review. Keep workbooks and demonstration fixtures separate from real company data.
- Follow [PoC validation](docs/PHASE08-VALIDATION.md) for local checks, isolated browser fixtures, provider verification, and backup and recovery. Report upstream, application host, and Docker evidence separately.
