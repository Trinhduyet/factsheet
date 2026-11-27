# Euroland GraphQL market data

## Integration contract

The backend uses an `IHttpClientFactory` typed client to POST JSON GraphQL requests to `https://dev.vn.euroland.com/tools/apigateway/graphql`. The body contains the supplied `operationName`, the matching document from `src/Factsheet.Web/GraphQL/`, and typed `variables`. The gateway query parameters are `companycode`, empty `lang`, and `name` set to the operation name. Only JSON content and response media types are sent; cookies and browser tracking headers are not forwarded.

The provided CURL contains `TickerUpdate` and `ChartHistory`; each document is stored separately. Investigation found the existing Share Graph configuration endpoint used by the provider page: `POST /tools/sharegraph3/api/sharegraph3/graphql` with `companyCode` and empty `lang` query parameters. Its observed configuration query returns `configuration.setting.instruments`. The minimal field selection in `CompanyConfiguration.graphql` was tested without `s`, cookies, or browser tracking headers. For `dk-cbg`, it returned the company name `CARLSBERG GROUP` and instrument `32864`; uppercase `DK-CBG` returned the same mapping.

Onboarding first resolves the code from provider configuration, then validates the selected ID with `TickerUpdate`. A single configured ID is selected automatically; with multiple IDs, one uniquely marked `default` is selected. Empty or ambiguous configuration allows manual InstrumentId entry. The mapping is persisted at `companies/{CompanyCode}/settings.json`; there is no global fallback. `TickerUpdate` must return the exact saved ID before market values are used.

`ShareDetail` was requested but is absent from the supplied CURL. Company name comes from the existing configuration response; share identity comes from `TickerUpdate`. `numberOfShares` remains `null` until the source request is supplied. No ShareDetail operation is guessed. `PeerIndices` remains out of scope.

## The `s` query parameter

The source CURL includes a captured `s` value, but its meaning is undocumented. Exact `TickerUpdate` and `ChartHistory` POSTs were verified from the browser against the supplied endpoint without `s`, cookies, or browser tracking headers and returned HTTP 200 with data. The backend omits `s`; recheck if the provider changes its gateway contract.

## Application routes

- `POST /api/market/resolve` — look up configured instruments for a CompanyCode; returns a unique ID or candidates requiring manual selection.
- `POST /api/market/validate` — validate a resolved or manually supplied InstrumentId against `TickerUpdate`; returns normalized identity and quote data.
- `POST /api/companies/onboard` — revalidate the instrument, create the company workspace, and persist its settings.
- `GET /api/market/{companyCode}/settings` and `PUT /api/market/{companyCode}/settings` — inspect or validate and save that company's mapping.
- `GET /api/market/{companyCode}/details` — company/share identity; share count remains null pending `ShareDetail`.
- `GET /api/market/{companyCode}/quote` — symbol, ISIN, market, currency, price, previous close, change, percentage, volume, open/high/low, official close, and timestamps.
- `GET /api/market/{companyCode}/history?from=...&to=...` — daily OHLCV values and timestamps from `ChartHistory`.

History defaults to the most recent 90 days, is limited to 366 days, and rejects future dates. Missing source values remain `null`; zero is retained when the source returns zero. Each company endpoint loads only that company's settings and verifies returned instrument IDs. The runtime reads share identity and price from one ticker request per render. Caller cancellation is propagated, configured timeouts return 504, and GraphQL errors and upstream failures are returned as market-data errors.

## Verification

Mock tests use recorded JSON and a fake HTTP handler; they do not call Euroland. Live tests have the `Category=Live` trait and are skipped unless explicitly enabled:

```powershell
dotnet test Factsheet.sln --filter "Category=Mock"
$env:FACTSHEET_RUN_LIVE_GRAPHQL_TESTS = "true"
dotnet test Factsheet.sln --filter "Category=Live"
```

The live test sends one resolver, one ticker and one daily history request for `DK-CBG`. Its history window starts 14 days before the latest trading date sent by `TickerUpdate` and ends no later than the following day. This verifies a bounded slice even if the development gateway's data is delayed.

Phase 08 upstream verification on 2026-11-26 used direct HTTPS requests from Node with the repository documents and the application's request variables. The resolver returned HTTP 200 and a single candidate, InstrumentId `32864`. `TickerUpdate` returned HTTP 200 with the matching instrument, price and quote timestamp. The quote timestamp was `2025-07-18T14:13:42.55Z`, so that snapshot should not be represented as current. The first 14-day history window relative to the host clock returned HTTP 200 with zero rows. A bounded retry anchored to the provider's latest advertised trading date returned HTTP 200 with 11 daily rows from a 2026-10-23 through 2026-11-07 request, all for InstrumentId `32864`. These requests omitted `s`, cookies and captured browser headers.

In the Windows sandbox, the .NET live test was initially blocked by `SEC_E_NO_CREDENTIALS` before the resolver returned an HTTP response. Running the same bounded test outside that sandbox exposed a real DTO mismatch: `TickerUpdate` sends `market.translation` as an object with `cultureName` and `value`. The typed DTO and fixtures now match the upstream shape. After that fix, the Windows .NET live test passed 1/1, including the resolver, non-null ticker price and timestamp, and matching InstrumentIds and a non-null close in the bounded history response. Certificate validation remained enabled. Container-to-upstream access requires a separate test from the deployed container.

`ShareDetail` remains blocked pending the source request, and share count stays null.

A separate Phase 08 HTTP smoke test used the actual authenticated Kestrel API with an isolated data root. `POST /api/companies/onboard` returned 201 for `dk-cbg`, persisted `32864` and returned normalized ticker values. A single bounded history request through `GET /api/market/dk-cbg/history` returned 11 points. The settings API read back the same mapping.
