---
name: scriban-runtime
description: Safely change Factsheet's public Scriban runtime, data bindings, dataset publication, chart configuration, or embed routes.
---

# Scriban runtime

Read `AGENTS.md`, `docs/ARCHITECTURE.md`, and `docs/SCRIBAN-RUNTIME.md` before changing public rendering.

- Keep public output as server-rendered HTML plus company CSS and trusted vanilla JavaScript; React remains management-only.
- Route every company file through `IFileStorage` and normalize CompanyCode before forming a path.
- Keep data source names closed in `DataSourceRegistry`. Resolve all market and company data under the current CompanyCode. Only published financial JSON is public.
- Pass JSON-derived ScriptObject/ScriptArray values to Scriban. Do not add application services, filesystem handles, credentials, template loaders, or arbitrary functions.
- Preserve null and unavailable values. Never seed made-up financial or market values.
- Validate templates, bindings, chart definitions, and CSS before saving/publishing; sanitize generated HTML before returning it.
- Maintain cancellation, loop/recursion/output/time limits, and tests for unsafe markup, invalid chart config, company scoping, and changing published data independently of templates.
- Chart behavior stays generic and uses `data-chart` placeholders. Load Highcharts only from the approved self-hosted path; do not install CDN dependencies or commit an unapproved licensed asset.
- The fixed self-hosted Highcharts route reads only `assets/highcharts.js` from the persistent data root. Keep the vendor file outside source control; see `docs/VISUAL-EDITOR.md` for staging and local validation.
- Apply the company session grant to `/preview/{CompanyCode}` and preview CSS. `/embed/{CompanyCode}/{language}` reads one published manifest for the full render. See `docs/PUBLISHING.md`.
- Apply exact CSP frame origins and exact-origin iframe resize `postMessage` behavior.
- Update the runtime docs and tests with behavior changes. Workbook ingestion converts to JSON before validation and publication. Public rendering remains independent of OpenRouter.
