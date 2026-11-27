import { defineConfig, devices } from "@playwright/test";

const baseURL = process.env.FACTSHEET_E2E_BASE_URL;
if (!baseURL) throw new Error("Run yarn test:e2e to start the isolated Factsheet test host.");

export default defineConfig({
  testDir: "./e2e",
  outputDir: "../.runtime/phase08-e2e-results",
  workers: 1,
  timeout: 90_000,
  reporter: "list",
  use: {
    ...devices["Desktop Chrome"],
    baseURL,
    trace: "retain-on-failure",
  },
});
