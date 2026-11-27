# Scriban factsheet runtime

## Company workspace

All paths are relative to the configured data root and use a normalized CompanyCode:

```text
companies/{CompanyCode}/
  template.scriban
  style.css
  bindings.json
  charts.json
  content.json                         optional company-authored JSON
  published.json                       active design and dataset selection
  designs/versions/{version}.json
  datasets/{datasetCode}/draft.json
  datasets/{datasetCode}/versions/{version}.json
```

`IFileStorage` is the storage boundary. The manifest selects immutable snapshots after approval. See [Publishing and rollback](PUBLISHING.md) for the workspace format, migration and compatibility checks.

## Controlled data sources

`bindings.json` declares a closed list of source names and safe template aliases:

```json
{
  "sources": [
    { "name": "company.profile", "alias": "company" },
    { "name": "market.quote", "alias": "quote" },
    { "name": "market.history", "alias": "history", "historyDays": 90 },
    { "name": "financial.datasets", "alias": "financial", "datasetCodes": ["annual"] },
    { "name": "company.content", "alias": "content" }
  ]
}
```

The registry allows `company.profile`, `company.content`, `market.quote`, `market.history`, and `financial.datasets` only. Aliases must be unique simple identifiers. History is limited to 1–366 days. Every market lookup uses the current normalized CompanyCode and its validated InstrumentId. Provider errors produce `available: false` and nullable fields; missing values are not changed to zero.

Financial sources expose the company's currently published JSON version as `financial.datasets.{datasetCode}.version` and `.data`. A useful table shape is:

```json
{
  "rows": [
    { "period": "FY2025", "revenue": null, "profit": null, "eps": null, "assets": null, "shareholders": null }
  ]
}
```

Replace nulls only with values from a real dataset. A missing published dataset has `available: false`; no sample financial values are seeded. `content.json` must be an object and is limited to 256 KB. Financial versions are limited to 5 MB and 32 JSON nesting levels.

Templates receive only JSON-derived `ScriptObject` and `ScriptArray` values. No service instances, filesystem object, secrets, or custom functions are imported. Scriban built-ins and template includes are disabled. Templates can use normal variable access and `if` / `for` statements. Escape or sanitize every generated page; the runtime sanitizes the final HTML and removes scripts, inline event attributes, forms, embedded objects, unsafe URL schemes, and unsupported elements.

## Chart configuration

`charts.json` contains generic definitions. `data-chart` in the HTML must match a configured `id`:

```json
{
  "charts": [
    {
      "id": "annual-revenue",
      "type": "column",
      "title": "Annual revenue",
      "source": "financial.datasets",
      "datasetCode": "annual",
      "dataPath": "rows",
      "categoryField": "period",
      "series": [
        { "name": "Revenue", "valueField": "revenue", "metric": "revenue", "color": "#147665" }
      ]
    }
  ]
}
```

Supported types: `line`, `area`, `column`, `bar`, `donut`. Sources are `market.history` and `financial.datasets`. Market data usually uses `dataPath: "data.points"`; financial data points to an array such as `rows`. Supported metric labels are `marketPrice`, `marketVolume`, `revenue`, `profit`, `eps`, `assets`, `shareholders`, and `custom`. The chart runtime is generic; metric names do not select hardcoded UI components. Null values stay null.

Charts use `window.Highcharts` from the self-hosted route at `FactsheetRuntime:HighchartsScriptPath` (default `/vendor/highcharts/highcharts.js`). The route serves only `assets/highcharts.js` from the configured persistent data root (`/data/assets/highcharts.js` in Compose). Stage an asset approved for this deployment in the volume and verify its license before production use; the vendor file is excluded from source control and the application image. The current chart types use the Highcharts core script without extra modules. If the asset is absent, page text and tables still render, and chart placeholders display an unavailable message.

## Validation and execution bounds

- Template: maximum 256,000 characters and 10,000 Scriban tags; parse errors prevent saving or publishing.
- Render: 2 seconds, at most 2,000 loop iterations, recursion depth 32, and output/string limit 1,000,000 characters by default.
- CSS: maximum 150,000 characters; imports, external `url()`, script-like expressions, escaped declarations, unbalanced delimiters, and HTML terminators are rejected.
- Bindings: maximum 64,000 characters, at most 10 sources, 50 dataset codes per binding.
- Charts: maximum 128,000 characters, at most 32 definitions and 12 series per chart; unknown JSON fields are rejected.
- Published financial data: maximum 5,000,000 UTF-8 bytes per version and combined per render, JSON depth 32.

Change these limits through `FactsheetRuntime` configuration only after reviewing memory and request-time effects. Cancellation flows from ASP.NET through GraphQL and template rendering.

## Routes and embedding

- `GET /embed/{CompanyCode}/{language}` renders the published design and the dataset versions pinned to the same company manifest. The language tag is available as `language` in Scriban.
- `GET /preview/{CompanyCode}` renders the current draft in the same-origin management iframe. It requires `FactsheetRuntime:PreviewEnabled` and a session with company access.
- [Publishing and rollback](PUBLISHING.md) documents the management draft, version, approval and rollback endpoints.
- `GET /api/companies/{CompanyCode}/content` and `PUT /api/companies/{CompanyCode}/content` maintain the small company-owned JSON object used by `company.content`.

Public responses set a restrictive Content Security Policy. Generated image URLs are restricted to same-origin raster assets, and the CSS validator blocks external loads. Set exact iframe parent origins in `FactsheetRuntime:AllowedParentOrigins`. The trusted runtime sends `factsheet.resize` to the same origin or an allowlisted referrer origin and supplies that exact target to `postMessage`.

The management preview uses the same-origin iframe and the real Scriban renderer/data resolver. The management UI reports unavailable registry values and unknown template aliases. It does not render a React approximation of the factsheet.

## Local checks

```powershell
dotnet build Factsheet.sln
dotnet test Factsheet.sln --filter "Category=Mock"
Set-Location ClientApp
yarn build
```

The runtime tests use local in-memory storage and mocked/no-network market dependencies. A live GraphQL check is separate and is not needed to validate Scriban output or HTML sanitization.
