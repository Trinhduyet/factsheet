---
name: graphql-market-data
description: Implement and verify Factsheet's Euroland GraphQL market-data integration without inventing operations, mappings, or credentials.
---

# GraphQL market data

Before changing the integration, read `AGENTS.md`, `docs/ARCHITECTURE.md`, `docs/GRAPHQL.md`, and the supplied `.graphql` documents.

- Use `IHttpClientFactory` through the typed Euroland client. Send POST JSON with the supplied `operationName`, query document, and variables.
- Keep each GraphQL operation in a separate `.graphql` file. Do not invent fields or operations when a source CURL is missing; ask for the request and keep unsupported fields null.
- Supplied CURL documents cover `TickerUpdate` and `ChartHistory`; `CompanyConfiguration` is the observed existing Share Graph resolver request. `ShareDetail` is not present in the supplied CURL yet; derive share identity from `TickerUpdate` and preserve `numberOfShares` as null until its document is provided.
- Do not include `PeerIndices` unless the active phase requires it.
- Never hardcode `s`, cookies, browser tracking IDs, bearer credentials, referrers, or user-agent headers. The tested `TickerUpdate` and `ChartHistory` calls work without `s` or cookies.
- Resolve CompanyCode using the existing Share Graph configuration endpoint and the source-observed `CompanyConfiguration.graphql` selection. Select a single configured ID, or a unique `default` among multiple IDs; if ambiguous or empty, allow manual entry.
- Persist the resolved or manually selected `InstrumentId` in that company's workspace settings. Use only that record for company-scoped API calls; never add a global fallback mapping.
- Company onboarding must validate the selected ID with `TickerUpdate` before creating the company record and settings. Reject an ID that conflicts with a unique configuration result and verify every returned instrument ID. Do not claim a manual mapping proves provider ownership when no unique config result exists.
- Verify upstream response instrument IDs match the requested mapping. Bound history ranges, propagate cancellation, distinguish timeout from caller cancellation, and preserve null values and upstream timestamps.
- Use deterministic mocked/recorded responses for normal unit tests. Keep live integration tests explicitly tagged and opt-in; never describe mock results as live verification.
- Keep the live probe to one resolver, one ticker, and a small history window anchored to the latest trading date in the ticker response. Preserve timestamps and report stale or empty upstream data, direct HTTPS results and application TLS results separately.
- Update `docs/GRAPHQL.md` when the endpoint contract, `s` behavior, mapping resolver, date bound, or test procedure changes.

## Current routes

`POST /api/market/resolve`, `POST /api/market/validate`, `POST /api/companies/onboard`, and per-company settings routes support lookup, validation, and persistence. The details, quote, and bounded history reads are `GET /api/market/{companyCode}/details`, `/quote`, and `/history`. Keep mock tests tagged `Category=Mock` and live tests tagged `Category=Live`; live tests must remain opt-in.
