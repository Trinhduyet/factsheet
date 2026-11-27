# Decisions

| Decision | Reason |
| --- | --- |
| One ASP.NET Core deployment with in-process business services | Keeps the initial product easy to build and operate while preserving service boundaries in code. |
| React + TypeScript + Vite, Tailwind CSS, and local shadcn/ui components | Provides a fast management UI without a separate frontend deployment. |
| Company metadata and workspace files use local filesystem storage | Matches the persistent Docker volume requirement and avoids an external storage dependency. |
| CompanyCode is uppercase, path-safe, stable after creation, and unique; maximum 600 | Keeps URLs and storage paths canonical while matching the initial company portfolio. |
| OpenRouter is the only planned AI provider; public templates use Scriban | Keeps provider and rendering choices explicit for later phases. |
| OpenRouter integration uses a small typed HttpClient rather than an agent framework | Preserves the OpenAI-compatible streaming/tool-call contract without adding a second orchestration stack. |
| OpenRouter model metadata is checked before generation and generated code must pass runtime validators | Catalog checks require image input, tools, text output, context and token bounds. Code generation is checked against the Scriban, CSS and JSON validators and preview. |
| The AI agent sees published dataset schemas but not financial values | Enables bindings and generic charts while reducing confidential data sent to the external model. |
| AI writes only company-scoped design drafts after validation and preview | Prevents dataset edits and automatic publication; publishing remains a separate management action. |
| Market-data InstrumentIds come from Share Graph configuration when unique and remain company-scoped | Ambiguous or missing configuration falls back to manual entry; `TickerUpdate` verifies the selected ID and no global mapping is used. |
| Only supplied GraphQL operations are implemented | Prevents guessed provider fields and query behavior; missing ShareDetail stays null until its source request is available. |
| Public layouts are company-owned Scriban, CSS, binding, and chart files | Each company can change its layout without rebuilding the SPA or deploying the application. |
| Public templates receive only values from a closed data-source registry | Prevents exposing services, filesystem handles, or secrets to template authors. |
| Design and financial publishing update one company manifest using an expected release ID | Public rendering pins a consistent selection. Compatibility checks complete before the atomic manifest replacement. |
| Public templates cannot add JavaScript; only the trusted runtime script executes | Keeps runtime behavior reviewable and separates design from application code. |
| Highcharts is loaded from an approved self-hosted asset path | Avoids a third-party CDN; when the asset is absent, chart placeholders explain the dependency. |
| Management and preview require a session with company grants | The designer can render the current draft in its iframe under the same policy used by the APIs. |
| Designer chat and checkpoints are stored with each company workspace | Conversation continuity and source restoration follow the same CompanyCode storage boundary as draft files. Screenshot bytes are sent only with their prompt and are not persisted in chat history. |
| Monaco is self-hosted and loaded only when Code or History is opened | Source editing works without a CDN and does not add the full editor to the initial management bundle. |

Deleting a company requires an administrator and removes its entire workspace.
