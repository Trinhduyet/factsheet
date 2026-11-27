---
name: factsheet-designer
description: Change Factsheet's React AI design workspace, source editor, chat history, checkpoints, or live draft preview.
---

# Factsheet Designer

- Read `AGENTS.md`, `docs/ARCHITECTURE.md`, and `docs/AI-HARNESS.md` before changing the designer.
- Keep React in management only. Preview must load `/preview/{CompanyCode}` in an iframe so the factsheet uses the actual Scriban renderer and registry.
- Keep workbook upload, conversion, and financial drafts on `/data/{CompanyCode}`. Designer data access is read-only and schema/metric focused.
- Store chat history and design checkpoints through `IFileStorage` under the normalized company workspace. Never store uploaded image bytes in chat history.
- Keep AI stream cancellation, SSE tool/status events, actionable errors, and company-specific reload behavior.
- Keep Monaco self-hosted and lazy loaded. Edit only `template.scriban`, `style.css`, `bindings.json`, and `charts.json`; save through the validated design API.
- Preserve preview, Code, and History workflows, responsive viewports, diff, undo, checkpoint restore, and separate save/publish controls.
- Follow `docs/VISUAL-EDITOR.md` for the full-screen workspace, Browse/Inspect modes, strict same-origin/session postMessage checks, selected-element context, safe persisted visual edits, and actual Playwright screenshots.
- Management, AI, and draft preview require an authenticated session and company access. Compare immutable versions and send the current release ID on publish or rollback. See `docs/PUBLISHING.md`.
- Run the frontend quality gates and `yarn test:e2e` using `docs/PHASE08-VALIDATION.md`. Report live OpenRouter verification separately.
