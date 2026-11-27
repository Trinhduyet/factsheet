---
name: factsheet-architecture
description: Apply Factsheet's single-deployable architecture and product constraints when changing services, management UI, storage, or future integration boundaries.
---

# Factsheet architecture

Before a change, inspect `AGENTS.md`, `docs/ARCHITECTURE.md`, and the current source. Implement only the phase the user requested.

- Keep ASP.NET Core capabilities in one deployable app; use in-process business services rather than adding microservices.
- Keep the React + TypeScript + Vite management app in `ClientApp`; ASP.NET Core serves its production build.
- Route company files through `IFileStorage`. Normalize and validate `CompanyCode` before forming a storage path. The Docker data root is `/data`.
- Preserve the four management route shapes and the 600-company limit.
- Future boundaries are OpenRouter only for AI, Scriban for public templates, GraphQL for market data, Excel-to-JSON for datasets, and HTML/CSS/vanilla JavaScript for public factsheets.
- Do not add Puck, Liquid, Redis, Kubernetes, Azure App Service, Azure Blob Storage, third-party website builders, or speculative service layers.
- Never commit real credentials. Update the narrow relevant docs when an architectural decision changes.
