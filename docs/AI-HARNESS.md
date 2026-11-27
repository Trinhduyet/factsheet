# OpenRouter AI Design Agent

Factsheet has one server-side AI provider: OpenRouter's OpenAI-compatible Chat Completions API at `https://openrouter.ai/api/v1`. The integration is a small typed `IHttpClientFactory` client; it does not add Microsoft.Extensions.AI or another agent framework. API keys are read from server environment variables and are never returned to React.

## Configuration and local operation

Set both variables in the server process or deployment secret store:

```powershell
$env:OPENROUTER_API_KEY = '<server secret>'
$env:OPENROUTER_MODEL = '<OpenRouter model id>'
dotnet run --project src/Factsheet.Web
```

For Compose, export those variables before `docker compose up`; `compose.yaml` passes them through without storing values. Do not add credentials to `appsettings*.json`, source, `.env.example`, logs, screenshots or test fixtures. With either setting missing, the stream emits `missing_credentials` or `missing_model` with a clear message and makes no model request.

Before generation, Factsheet filters the OpenRouter model catalog for image input, text output and `tools`. It verifies the configured model's metadata, an 8K context minimum and a supported output token cap. OpenRouter rejects combining `category` with `supported_parameters`. The model must generate Scriban, CSS and JSON that pass Factsheet validation and render in the preview before checkpoint save. Configure the model explicitly.

## Request lifecycle

The management designer sends a POST to `/api/ai/design/{companyCode}/stream`. The route CompanyCode is normalized and fixed for the entire session. The request includes `mode: "chat" | "build"` (default `build` for older clients), conversation text, optional PNG/JPEG/WebP reference images, and optionally `selection: { elementId, expectedRevision }`. The server resolves the selected ID against the current rendered draft and verifies its revision, type, section, template source, CSS, binding and chart context. Client-provided element names or file snippets are never authoritative. The OpenRouter key stays on the server.

`chat` uses read-only, bounded source excerpts and dataset schemas; its OpenRouter request disables tool calls and cannot save a draft. `build` uses the inspect/edit/validate/preview/save loop. A selected-element build exposes `get_selected_element` and `update_selected_element`; whole-file write and patch tools are removed and rejected by the tool session. The selected edit tool binds the server-verified element ID and revision, so a model cannot redirect it to another company or element. Elements without an explicit source `data-fs-id` may be inspected but cannot be edited through this selected scope. Destructive actions require a separate explicit confirmation path and are unavailable through this agent tool.

The event stream reports `plan`, status, streamed text, tool start/result, changed file, validation, preview, token usage, completion, cancellation where the connection remains open, or a typed error. Build never publishes.

Designer conversation state is loaded and saved through `GET`/`PUT /api/designs/{companyCode}/chat-history`. Draft history uses `GET /api/designs/{companyCode}/checkpoints`, `GET /api/designs/{companyCode}/checkpoints/{revision}`, and `POST /api/designs/{companyCode}/checkpoints/{revision}/restore`.

Each turn is bounded to 4,000 prompt characters, 12 prior user/assistant turns, 3 reference images (1.5 MB each, 3 MB total), 6 model passes, 20 tool calls, 3,072 completion tokens per pass, 12,000 reported total tokens, and 180 seconds overall. Client cancellation stops the request, model stream and tools. Image bytes and conversation content are not logged. Usage logs contain CompanyCode, model id, iteration/tool counts and token counts only.

The system prompt and server tool gates enforce:

1. Inspect company context, all four design files, approved data sources, dataset schemas and metrics.
2. Generate or edit only `template.scriban`, `style.css`, `bindings.json`, or `charts.json` in an in-memory draft.
3. Validate the current revision with the existing template, CSS, binding and chart validators.
4. Render through the real Factsheet data resolver and Scriban renderer. Only a summary or errors return to the model; rendered financial values and HTML do not.
5. Repair within the same bounds and revalidate/re-render.
6. Save a draft checkpoint only when the current revision passed validation and preview.

The agent cannot pass a CompanyCode in tool arguments, access arbitrary paths, write dataset files, change company settings, execute commands, edit application source, read credentials or publish. `get_dataset_schema` reads only published datasets and returns field names/types, not their financial values. Market contracts describe normalized fields; the model does not receive live quote/history values.

The GraphQL integration currently uses only the supplied `TickerUpdate` and `ChartHistory` documents. `ShareDetail` was not supplied, so `numberOfShares` remains null; the agent must not infer a share count. The captured `s` query value is omitted, and `PeerIndices` stays out of scope. The agent consumes normalized registry contracts and never sends GraphQL requests itself; details are in `docs/GRAPHQL.md`.

## Controlled tools

| Tool | Scope |
| --- | --- |
| `get_company_context` | Current profile and validated market mapping metadata; no live financial values |
| `get_selected_element` | Server-verified element context for selected scope; no client-selected source is trusted |
| `update_selected_element` | In-memory edit of that exact source element using controlled actions; selected scope only |
| `list_design_files`, `read_design_file` | Exact four presentation files only |
| `write_design_file`, `patch_design_file` | In-memory edits to those files; inspection must complete first |
| `get_data_sources` | Closed `DataSourceRegistry` contract |
| `get_dataset_schema` | Published JSON shape and version; values omitted |
| `get_available_metrics` | Supported generic chart types and metric names |
| `validate_design` | Existing template/CSS/bindings/charts validators |
| `render_preview`, `get_render_errors` | Real renderer summary and repair diagnostics |
| `save_checkpoint` | Saves draft files after successful validation and preview; never publishes |

## Errors and recovery

SSE `error` events carry `code`, a user-facing message and a retryable flag. Codes distinguish missing key/model, rejected key (`401`), insufficient credits (`402`), rate limit (`429`), unsupported model capabilities, provider/network failures, timeout, malformed image/request, stale selection, and bounded-loop limits. Provider error bodies are not returned because they can contain request/account metadata. A failed render leaves the draft unsaved; a failed tool result is returned to the model for bounded repair. Stale or invalid selections fail before any provider call. The selected element revision is checked again before saving, so a concurrent manual edit cannot silently overwrite a changed draft.

The management APIs, AI stream, and draft preview require a session with access to the company. See [Management access](MANAGEMENT-AUTH.md). The per-company chat history persists message text and screenshot filenames under `companies/{CompanyCode}/designer/chat-history.json`. Checkpoints snapshot the four design files and are capped at 50 per company.

The React designer offers Chat and Build modes and page or selected-element scope. Chat's model request has no tools and cannot save files. A selected Build request sends a stable element ID and expected SHA-256 revision; the backend resolves section name, type, source snippet, relevant CSS, binding and chart configuration from the authorized company draft. Direct visual transformations and the `factsheet.editor.v1` selection bridge are documented in [Visual editor](VISUAL-EDITOR.md). Every element target and revision is rechecked server-side before saving.

## Verification

Mock tests use recorded-shaped model catalog/SSE/error fixtures and in-memory company storage. Run:

```powershell
dotnet build Factsheet.sln
dotnet test Factsheet.sln --no-build --filter 'Category=Mock'
Set-Location ClientApp
yarn build
```

Phase 06 browser smoke verification used the real ASP.NET Core host and browser against `/designer/{CompanyCode}`: live draft iframe, missing-credential SSE error, Monaco source editing/save, checkpoint diff/restore, responsive viewport selection, and navigation to Data and back with chat history retained. The automated agent integration test uses a fake OpenRouter HTTP handler and verifies a screenshot-bearing request can inspect, edit, validate, render, and save without publishing.

Live OpenRouter verification is separate and requires both server environment variables, an eligible model, network access and account credits. Never place the key on a test command line or in test output. OpenRouter references: [model catalog and capability metadata](https://openrouter.ai/docs/api/api-reference/models/get-models), [Chat Completions](https://openrouter.ai/docs/api/api-reference/chat/send-chat-completion-request?explorer=true), [image input](https://openrouter.ai/blog/tutorials/send-image-llm/), and [streaming](https://learn.openrouter.ai/courses/first-request/stream-it).

Phase 08 covers the fixture generation and follow-up flow with a mocked HTTP provider. The local browser workflow uses explicit demonstration data and exercises management and the public runtime without provider credentials. Live generation requires a configured deployment and a separate limited two-turn verification.
