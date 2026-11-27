# Factsheet PoC validation

## Local checks

Run the following with Node 22.12 or later, Yarn 4.9.2, and .NET SDK 10.

```powershell
Set-Location ClientApp
yarn install --frozen-lockfile
yarn typecheck
yarn lint
yarn build
yarn playwright install chromium --only-shell
Set-Location ..
dotnet build Factsheet.sln
dotnet test Factsheet.sln
dotnet test Factsheet.sln --filter 'Category=Capacity' --logger 'console;verbosity=detailed'
Set-Location ClientApp
yarn test:e2e
```

The browser suite starts a local app with an isolated data directory and short-lived test accounts. It uses explicit demonstration data. The backend suite separately exercises mocked AI requests, company authorization, sanitization, invalid workbooks, concurrent publication and the capacity limit. The capacity check creates and reopens 600 synthetic filesystem workspaces using eight workers. It makes no provider requests and is not a throughput target.

## Phase 08 results

| Check | Observed result |
| --- | --- |
| Yarn frozen install, TypeScript, ESLint, Vite | Passed. Yarn 4 warns that the frozen-lockfile flag is an alias for `--immutable`. Vite warns about the lazy Monaco chunk size. |
| .NET build and default tests | Build passed. 47 tests passed, with the opt-in live test skipped in the default run. NuGet reported NU1900 for the unreachable vulnerability feed. |
| Browser workflow | Playwright passed 2/2 against Kestrel. It covered actual XLSX upload and conversion, invalid file rejection, authorization, both starter layouts, Monaco comparison, dataset and design publishing, public iframe resize checks, and rollback. |
| API and persistence | Local HTTP tests covered upload authorization, import without implicit save, publishing and concurrency conflicts. After a Kestrel process restart, the same data root returned identical manifest and public HTML, and the design and dataset versions were readable. |
| Workspace concurrency | Created and reopened 600 isolated workspaces with eight workers in 1.78 seconds on the test host. Workspace 601 was rejected. |
| Euroland | The opt-in .NET test passed 1/1. Authenticated local onboarding also created `DK-CBG`, persisted `32864`, and retrieved ticker data plus 11 daily history points. The quote timestamp was stale. `ShareDetail` awaits the source CURL. |
| OpenRouter | Mocked generation and follow-up passed. The browser verified the missing configuration response. Live model generation awaits server credentials and an eligible model. |
| Docker | Compose configuration passed. Build and startup were blocked because Docker Desktop's Linux engine named pipe was unavailable after startup attempts. Container health, volume restart, and backup and restore commands remain unverified. |

The browser exercised the existing Qomel and Abu Dhabi Aviation inspired layouts with demonstration data. The original screenshots and an official workbook were unavailable. The approved self-hosted Highcharts asset is still required to verify chart drawing. Market and financial bindings remain inspectable when the chart asset is absent.

## Live workflow

1. Start the Compose project and verify `/health`. Use a named test project for an isolated volume. Configure management sign-in and HTTPS using [Management access](MANAGEMENT-AUTH.md).
2. Onboard or select `dk-cbg`. Confirm the resolved `32864` and inspect quote and history. See [GraphQL verification](GRAPHQL.md) for live test opt-in and ShareDetail status.
3. Upload an approved financial workbook in Excel Data. Review and publish the selected worksheet as a dataset. See [Dataset workflow](DATASETS.md).
4. Configure OpenRouter with a vision and tools capable model. In Designer, use a design reference and ask for share price and history bindings from the market registry, with key figures, revenue and EPS from the dataset. Inspect Scriban preview and validate a follow-up layout revision. See [AI harness](AI-HARNESS.md).
5. Create and approve an immutable design version. Open `/embed/{companyCode}/en`, publish an updated dataset, and confirm the design version stays fixed. Restart Compose and verify the same iframe URL and manifest. Roll back the design to an earlier approved version. See [Publishing and rollback](PUBLISHING.md).

Keep provider probes small. Standard tests do not require a live OpenRouter or GraphQL connection. Demo workspaces must use synthetic company codes and explicitly labeled fixture values.

## Backup and recovery

Back up `/data` as one consistent snapshot with the app stopped. It includes manifests, immutable versions, settings and drafts. Back up deployment secrets separately. This example uses a host directory outside the build context and the existing application image as a temporary archive helper.

```powershell
$backupFolder = (New-Item -ItemType Directory -Force "$env:USERPROFILE/factsheet-backups").FullName
$archive = "factsheet-$(Get-Date -Format yyyyMMdd-HHmmss).tar.gz"
docker compose stop factsheet
try {
    docker compose run --rm --no-deps -T --user 0 --entrypoint tar -v "${backupFolder}:/backup" factsheet -C /data -czf "/backup/$archive" .
    if ($LASTEXITCODE -ne 0) { throw 'Backup failed.' }
    Get-FileHash (Join-Path $backupFolder $archive) -Algorithm SHA256
} finally {
    docker compose start factsheet
}
```

Restore only a trusted archive with its verified checksum. Use a fresh Compose project so the active volume remains available for recovery. Start the restored project only when the target port is available.

```powershell
docker compose -p factsheet-restore build
docker compose -p factsheet-restore run --rm --no-deps -T --user 0 --entrypoint tar -v "${backupFolder}:/backup:ro" factsheet -C /data -xzf "/backup/$archive"
docker compose -p factsheet-restore up -d
```

Before switching traffic, verify `/health`, authenticated company access, release versions and representative public pages. Check that the app user can write to the restored volume. `docker compose down` preserves volumes. See [Docker's Compose reference](https://docs.docker.com/reference/cli/docker/compose/) for project and lifecycle options.
