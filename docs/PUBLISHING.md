# Publishing and rollback

Sign in with access to the company before using Designer or Excel Data. Configure accounts and HTTPS using [Management access](MANAGEMENT-AUTH.md).

## Design

1. Save your draft in Designer. Use **Validate** in **Versions** to check the four presentation files.
2. Create an immutable version and inspect it. Select another version, the published version or the draft as the comparison source.
3. Select the approved snapshot and publish. To restore an earlier layout, select it and choose **Roll back to selected version**. This updates the public design while keeping the current financial dataset selections and the working draft.

## Financial datasets

Open Excel Data, choose the dataset code and import a workbook or enter JSON. Review, validate and save the draft. Create an immutable version before approving it for publication. Select an older version to roll back. These actions keep the selected design and its files intact. See [Dataset workflow](DATASETS.md).

Publish the datasets required by a design before publishing the design. Factsheet checks the referenced dataset codes, payload size and chart paths against the proposed release, then renders the proposed design with real financial data and an unavailable market feed. This validation does not contact GraphQL or OpenRouter. For each bound dataset, the active design records the version used to establish its expected field shape. A later dataset version can add fields or update values, including null scalar values, but must preserve the established structure and observed types. A rollback must pass the same checks. An incompatible schema change can be staged under a new dataset code before approving a matching design.

## Release manifest and concurrency

The application writes one `companies/{CompanyCode}/published.json` per company. It contains the company and release IDs, design version, dataset versions, binding baseline versions, and metadata for the latest operation (account, timestamp, action, and previous release ID). Design snapshots live under `designs/versions/{version}.json`. Dataset drafts and snapshots live under `datasets/{datasetCode}/draft.json` and `datasets/{datasetCode}/versions/{version}.json`.

Each publication handler checks the expected release version under an in-process lock, validates the proposed selection and atomically replaces the manifest as its final write. A failed validation or stale release leaves the prior manifest untouched. On a stale version response, review the refreshed release before retrying. Run one application instance per data volume because the compare-and-write lock is process local.

Companies published before Phase 07 can still render from their legacy pointers. Their first Phase 07 publication carries forward those versions into the manifest. The initial expected release ID is `0`. If a manifest exists but is invalid, Factsheet reports an error instead of falling back to older pointers.

## Public iframe

`/embed/{CompanyCode}/{language}` is stable across releases. The earlier `/embed/{CompanyCode}` route defaults to English. The tag sets the document language and the Scriban `language` variable. Authors supply any translated content in their design or data.

Copy the iframe snippet from **Site Widget** in the company CMS workspace. Add the exact parent origin, including scheme and nondefault port, to `FactsheetRuntime:AllowedParentOrigins` before embedding on another site. For example, set `FactsheetRuntime__AllowedParentOrigins__0` in the server environment. The trusted runtime sends resize messages only to the allowed referrer origin. The provided listener verifies both the sender origin and the iframe window. Private draft previews accept same-origin embedding only.

Public rendering reads one manifest and the immutable versions it references. It uses Scriban and the approved runtime assets and can serve published pages without an OpenRouter key. GraphQL data can still load for a design that uses market bindings. An absent market feed is represented as unavailable.

## Management API

| Action | Methods and paths |
| --- | --- |
| Read release and get the expected version | `GET /api/releases/{companyCode}` |
| Save and validate a design draft | `PUT /api/designs/{companyCode}`, `POST /api/designs/{companyCode}/validate` |
| Create, list and read design versions | `POST/GET /api/designs/{companyCode}/versions`, `GET /api/designs/{companyCode}/versions/{version}` |
| Save and validate financial JSON | `GET/PUT /api/datasets/{companyCode}/{datasetCode}/draft`, `POST /api/datasets/{companyCode}/{datasetCode}/validate` |
| Create, list and read dataset versions | `POST/GET /api/datasets/{companyCode}/{datasetCode}/versions`, `GET /api/datasets/{companyCode}/{datasetCode}/versions/{version}` |
| Publish or roll back | `POST {design-or-dataset-base}/publish` or `/rollback`, with `version` and `expectedReleaseVersion` |

Publishing responses include the new manifest. HTTP 409 indicates an optimistic concurrency conflict. HTTP 422 indicates a dataset or binding incompatibility. Management displays validation and publication errors for correction.
