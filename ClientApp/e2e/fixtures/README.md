# Browser test fixtures

`financial-demonstration.xlsx` is a synthetic Excel workbook generated for the local Playwright tests. Its `Annual` sheet contains the headers `period`, `revenue`, and `eps` and one row labelled `PoC demonstration 2025`. Numeric cells `101` and `1.25` are test values with no connection to company filings. They exercise number conversion and the dataset binding.

The tests compare the two starter layouts already in the application. They create no market mappings and do not contain company reference screenshots.
