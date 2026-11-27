# Factsheet visual editor

The management designer renders the actual Scriban draft at `/preview/{CompanyCode}` inside an iframe. React supplies the surrounding editor; the factsheet remains sanitized HTML, company CSS and trusted vanilla JavaScript. Public `/embed` output never includes inspector assets.

## Preview bridge

The client creates a random canonical UUID for each editor session and passes it as `editorSession`. The server validates that UUID and adds editor metadata, `factsheet-inspector.js`, and `factsheet-inspector.css` only to that authorized draft response. The `factsheet.editor.v1` protocol requires the expected `event.source`, same origin, matching session ID, known message type, and bounded payload fields. Parent commands target the exact application origin. Browse mode removes overlay interaction so chart controls work normally; Inspect mode reports hover and selection details from the rendered DOM.

The bridge supports preview-to-tree selection, tree-to-preview scroll/select, selection retention after refresh, and a floating action bar. Element names, types, bindings, and IDs come from rendered markup plus the validated chart/binding definitions. IDs generated only for the rendered tree are read-only. AI generated templates should persist unique `data-fs-id` and `data-fs-name` source attributes for elements that need direct editing.

## Source-aware edits

`GET /api/designs/{CompanyCode}/structure` returns the rendered structure and a SHA-256 revision of the four design files. `POST /api/designs/{CompanyCode}/visual-edit` requires that revision and a stable element ID. The server re-resolves the ID, checks the revision while holding the draft mutation gate, applies an allowlisted operation, validates the resulting files, and saves a checkpoint. A stale revision returns `409`; an unsupported or unsafe source transformation returns `422` for AI-assisted editing.

Direct edits support static leaf text, approved CSS values, chart title/type/first-series color, section naming, visibility, safe static duplication/deletion/reordering, and adding a sibling section. Dynamic Scriban or nested HTML blocks fail closed when a source-span transformation cannot be made safely. Financial JSON is never written by these operations. Advanced table structure or chart configuration that is not exposed by the current property controls should use selected-element Build mode; Data remains an independent page.

## AI context

Chat mode passes bounded read-only workspace excerpts and schemas with no tools enabled. Build mode can target the whole factsheet or one server-verified selection. The request includes only the selected element's stable ID and current workspace revision; the server re-resolves its section, type, source snippet, related CSS, binding and chart configuration before sending context to OpenRouter. Selected-element tool sessions cannot redirect the target or write unrelated datasets. See [AI Harness](AI-HARNESS.md).

## Highcharts asset

The chart route serves only `assets/highcharts.js` from the configured data root (`/data/assets/highcharts.js` in Compose), with a fixed URL and a 1 MB cap. Keep the vendor file outside Git and the application image. After Compose starts, stage an asset approved for this deployment with:

```powershell
docker cp .\highcharts.js <factsheet-container>:/data/assets/highcharts.js
```

The persistent `/data` volume retains it through container restarts. Production use requires an asset and license that cover the Factsheet deployment. The editor chart controls currently expose type, title and series color; the runtime still preserves missing values and displays an unavailable message when a source or asset is absent.

For a local browser run, set `FACTSHEET_HIGHCHARTS_ASSET` to the local vendor file path before `yarn test:e2e`. The isolated harness copies it into its temporary data root and removes that data after the run.

## Browser checks

Run the frontend checks and `yarn test:e2e` as documented in [PoC validation](PHASE08-VALIDATION.md). The visual browser workflow verifies real iframe rendering, a JSON-backed Highcharts chart, text/chart edits persisted to source files, safe section actions, company isolation, preview/public separation, and 1920×1080 and 1440×900 screenshots. Browser checks with no OpenRouter credentials verify the explicit missing-configuration path; they do not claim live model generation.
