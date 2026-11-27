# Dataset workflow

Open **Excel Data** for the company, choose a dataset code such as `annual`, and upload a macro-free `.xlsx` workbook. Enter an exact worksheet name to select it explicitly, or leave the name blank to use the first worksheet. Import loads the converted JSON into the editor. Review the result, validate it, save the draft, create an immutable version, and select that version for publication.

The first nonempty worksheet row contains unique field names. Use simple identifiers such as `period`, `revenue`, and `eps`, and preserve their casing across releases. Each following nonempty row becomes an object in `rows`. The importer preserves text, numbers, booleans and blank cells as null. Use text for period labels and identifiers such as ISIN. Excel display formats and date serial styles do not turn numeric cells into dates or strings.

| period | revenue | eps |
| --- | ---: | ---: |
| DEMO ONLY | 12 | 0.45 |

This row is synthetic. Use an approved workbook for real company data.

The importer accepts uploads up to 5 MB, with up to 256 archive entries, 24 MB total uncompressed and 8 MB per entry. It accepts at most 10,000 data rows, 64 columns and 8,192 characters per text cell. The resulting JSON must also satisfy the runtime dataset size limit. Convert formula cells to values before uploading. Malformed archives, merged cells in the selected sheet, formulas, error cells, macros, and external references are rejected. The original uploaded file is discarded after conversion.

`POST /api/datasets/{companyCode}/{datasetCode}/import` accepts multipart form data with fields `file` and optional `worksheet`. It requires a management session with access to the company and returns `json`, `worksheet` and `rowCount`. Separate draft and publication calls control when values become visible. See [Publishing and rollback](PUBLISHING.md) for immutable versions, compatibility checks and rollback.
