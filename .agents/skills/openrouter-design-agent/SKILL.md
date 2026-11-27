---
name: openrouter-design-agent
description: Change Factsheet's custom OpenRouter design agent, tools, SSE stream, or Designer integration.
---

# OpenRouter design agent

Read `AGENTS.md`, `docs/ARCHITECTURE.md`, and `docs/AI-HARNESS.md` before changing the AI boundary.

- OpenRouter is the sole AI provider at `https://openrouter.ai/api/v1`; keep the API key and selected model server-side in `OPENROUTER_API_KEY` and `OPENROUTER_MODEL`.
- Validate the configured model through OpenRouter catalog metadata for image input, text output, `tools`, context size and output-token bounds. OpenRouter rejects combining `category` and `supported_parameters`. Treat passing Factsheet Scriban/CSS/JSON validation and preview as the code-generation check.
- Keep the single typed `IHttpClientFactory` client and one bounded agent loop. Preserve SSE content/tool/status/usage/error events, cancellation, timeout, iteration/tool/token limits and safe error mapping.
- Preserve `chat` as a read-only mode: use bounded company-specific source excerpts and dataset schemas, disable tool calls at OpenRouter, and never write a checkpoint. `build` follows inspect, edit, validate, preview, repair and draft save, with plan/file/validation/preview events.
- For selected-element Build, verify the requested ID and workspace revision from the current rendered draft on the server. Derive element type, section, template source, CSS, binding and chart context there; never trust client-provided snippets or model-provided IDs. Use only controlled selected-element edits, preserve unrelated sections and recheck the revision before draft save. Generated inspector IDs without an explicit source marker are inspect-only. Destructive edits need separate explicit user confirmation.
- Fix every session to the normalized route CompanyCode. Never accept a tool-provided company code or arbitrary path. Limit writes to the four presentation files and save only after the current revision validates and previews.
- Do not let AI write datasets, company settings, app source, secrets or public design pointers. Do not add shell execution, arbitrary JavaScript or automatic publication.
- Send dataset schemas without financial values. Do not log prompts, image contents, credentials, or provider response bodies.
- Apply the management session and company grant before starting an AI stream or serving a draft preview. Public rendering reads the published manifest independently of OpenRouter.
- Add mock tests for model capability checks, streaming/error mapping, company/path scope, bounded repair/save behavior, and financial dataset preservation. Report live OpenRouter calls separately; they require configured credentials, eligible model, network access, and credits.
- For the PoC, verify one design generation and one follow-up with a labeled dataset and a provided reference. Record whether validation and draft save succeed.
- Update `docs/AI-HARNESS.md` with contract changes. Do not integrate Lovable, v0, Shopify Sidekick, Puck, or external builder SDKs.
