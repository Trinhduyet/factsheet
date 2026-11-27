# Roadmap

## Phase 01 — Foundation (complete)

Single ASP.NET Core deployment, React/Vite management shell, four company routes, filesystem-backed company CRUD, 600-code limit, health endpoint, and persistent Docker volume.

## Phase 02 — Company management and market data (in progress)

Company onboarding with validated per-company InstrumentId mappings, GraphQL quote and bounded historical OHLCV, and a market-data inspection view in company settings. The supplied `ShareDetail` CURL is still needed before number-of-shares data can be implemented; unsupported fields stay null.

## Phase 03 — Financial dataset ingestion (implemented in Phase 08)

Excel Data accepts bounded `.xlsx` workbooks and converts a worksheet to a reviewable JSON draft. Version selection stays independent of design. See [Dataset workflow](DATASETS.md).

## Phase 04 — Dynamic Scriban runtime (implemented)

Implemented: editable per-company HTML/Scriban, CSS, binding and chart files, safe data resolution, sanitized HTML, generic chart placeholders, embed and draft preview routes, and two distinct starter layouts. The approved self-hosted Highcharts asset is still absent, so chart placeholders report that limitation.

## Phase 05 — OpenRouter AI design agent (implemented)

Implemented: server-side OpenRouter configuration, model capability validation, bounded image-aware SSE chat, company-scoped design tools, schema context, validation and repair, and draft-only checkpoints. Live provider verification requires deployment credentials and an eligible model.

## Phase 06 — Factsheet AI-first Designer (implemented)

Implemented: company designer with persistent conversation history, screenshot prompts, streamed status and cancellation, self-hosted Monaco, live Scriban preview, source diff and checkpoint restoration. Excel Data remains a separate route.

## Phase 07 — Publishing and version management (implemented)

Independent versioning and approval for designs and datasets, compatibility checks, rollback, and an atomic company release manifest. Published factsheets use stable language URLs. Company-scoped management sessions protect all management and preview routes. See [Publishing and rollback](PUBLISHING.md).

## Phase 08 — PoC integration and hardening

Added workbook import, reproducible browser checks, deployment configuration and recovery instructions, and a 600-workspace concurrency check. Live acceptance is tracked in [PoC validation](PHASE08-VALIDATION.md).

## Phase 09 — Designer workspace UX (implemented)

Full viewport workspace, resizable/collapsible inspector and chat, preview/Code/History/Versions tabs, responsive iframe sizes, browse/inspect controls, diagnostics disclosure, and screenshot capture at desktop sizes. Excel Data remains separate.

## Phase 10 — Visual Inspector Bridge (implemented)

Authorized draft-only `factsheet.editor.v1` bridge with origin, source-window, schema, and UUID checks; rendered tree metadata; hover/selection overlay; tree synchronization; selection restore after refresh; and a browse mode that leaves charts interactive. Public embed output does not include inspector scripts. See [Visual editor](VISUAL-EDITOR.md).

## Phase 11 — Source-aware visual editing (implemented with bounded fallbacks)

Revision-checked text, CSS, chart title/type/color, visibility, rename, add, duplicate, delete, and safe sibling reordering persist as design drafts and checkpoints. Dynamic Scriban/nested structures that cannot be mapped safely return a clear fallback error for AI selected-element editing. The current property panel does not expose advanced table column formatting or the full chart axis/legend/data-label schema.

## Phase 12 — Context-aware OpenRouter modes (implemented; live provider run pending)

Read-only Chat disables tools and draft writes. Build supports page or server-verified selected-element scope, with SSE plan/tool/file/validation/preview/completion events and revision rechecks. Mock tests verify provider behavior; live generation needs configured server credentials and credits.

## Phase 13 — Integration fixes (partially verified)

Live GraphQL test uses only the documented DK-CBG resolver, ticker and bounded history requests; `ShareDetail` remains unavailable and number-of-shares stays null. A self-hosted Highcharts asset was staged from the local environment for chart rendering tests, but its current production license entitlement has not been verified. `DEMO-NEMOTRON` remains unmapped and its annual data remains unpublished; charts are validated with a separately labeled synthetic workspace instead of invented company values. Docker validation status is documented in [PoC validation](PHASE08-VALIDATION.md).

Keep these integrations within the existing single deployable application and persistent `/data` volume.
