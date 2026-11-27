import { join } from "node:path";
import { expect, test, type APIRequestContext, type Page } from "@playwright/test";

const workbook = join(__dirname, "fixtures", "financial-demonstration.xlsx");
const workbookMime = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
const companyCode = "POC-ADA";
const companyName = "PoC demonstration company";
const revisedHeading = "PoC demonstration revised layout";
const initialPeriod = "PoC demonstration 2025";
const updatedPeriod = "PoC demonstration 2026";

type Release = { designVersion: string; datasetVersions: Record<string, string> };

async function signIn(page: Page, userName: string) {
  await page.goto("/companies");
  await expect(page).toHaveURL(/\/login/);
  await page.getByLabel("Username").fill(userName);
  await page.getByLabel("Password").fill(process.env.FACTSHEET_E2E_PASSWORD ?? "");
  await page.getByRole("button", { name: "Sign in" }).click();
  await expect(page).toHaveURL(/\/companies$/);
}

async function createCompany(api: APIRequestContext, code: string, name: string) {
  const result = await api.post("/api/companies", {
    data: { companyCode: code, name, description: "Synthetic browser test workspace" },
  });
  expect(result.status()).toBe(201);
}

async function loadRelease(api: APIRequestContext): Promise<Release> {
  const response = await api.get(`/api/releases/${companyCode}`);
  expect(response.ok()).toBeTruthy();
  return response.json();
}

async function publishDataset(page: Page) {
  await page.getByRole("button", { name: "Validate JSON" }).click();
  await expect(page.getByRole("status").filter({ hasText: /valid/i })).toBeVisible();
  await page.getByRole("button", { name: "Save dataset draft" }).click();
  await page.getByRole("button", { name: "Create version from saved draft" }).click();
  await page.getByRole("button", { name: "Publish selected version" }).click();
  await expect(page.getByRole("status").filter({ hasText: "Published dataset version" })).toBeVisible();
}

async function publishDesign(page: Page) {
  await page.getByRole("tab", { name: "Versions" }).click();
  await page.getByRole("button", { name: "Validate draft" }).click();
  await expect(page.getByRole("status").filter({ hasText: "Design validation passed" })).toBeVisible();
  await page.getByRole("button", { name: "Create version from saved draft" }).click();
  await page.getByRole("button", { name: "Publish selected version" }).click();
  await expect(page.getByRole("status").filter({ hasText: "Published design version" })).toBeVisible();
}

async function waitForPreviewReload(page: Page, title: string, previousSource: string | null) {
  const frame = page.locator(`iframe[title="${title}"]`);
  await expect.poll(() => frame.getAttribute("src")).not.toBe(previousSource);
  const currentSource = await frame.getAttribute("src");
  await page.waitForFunction(({ iframeTitle, src }) => {
    const iframe = Array.from(document.querySelectorAll("iframe")).find(item => item.title === iframeTitle) as HTMLIFrameElement | undefined;
    return Boolean(iframe && iframe.getAttribute("src") === src && iframe.contentDocument?.readyState === "complete");
  }, { iframeTitle: title, src: currentSource });
}

test("PoC workbook, draft, immutable versions, published iframe and rollback", async ({ page, browser, baseURL }) => {
  await page.setViewportSize({ width: 1920, height: 1080 });
  const pageErrors: string[] = [];
  page.on("pageerror", error => pageErrors.push(error.message));
  await signIn(page, "poc-admin");
  await createCompany(page.request, companyCode, companyName);
  // DK-CBG selects the Qomel-inspired starter. This isolated workspace has no instrument mapping.
  await createCompany(page.request, "DK-CBG", "PoC Qomel layout demonstration");

  await page.goto(`/data/${companyCode}`);
  const editor = page.getByRole("textbox", { name: "Dataset JSON" });
  await expect(editor).toBeEnabled();
  await page.getByLabel("Excel workbook").setInputFiles({
    name: "invalid-demonstration.xlsx",
    mimeType: workbookMime,
    buffer: Buffer.from("This payload is deliberately not an Excel workbook."),
  });
  await page.getByRole("button", { name: "Import workbook" }).click();
  await expect(page.getByRole("alert")).toContainText(/Excel|workbook|archive/i);
  await page.getByLabel("Excel workbook").setInputFiles(workbook);
  await page.getByRole("button", { name: "Import workbook" }).click();
  await expect(editor).toHaveValue(/PoC demonstration 2025/);
  expect(JSON.parse(await editor.inputValue())).toEqual({ rows: [{ period: initialPeriod, revenue: 101, eps: 1.25 }] });
  await publishDataset(page);

  await page.goto("/designer/DK-CBG");
  await expect(page.frameLocator('iframe[title="DK-CBG live factsheet preview"]').locator(".qomel-layout")).toBeVisible();
  await expect(page.frameLocator('iframe[title="DK-CBG live factsheet preview"]').getByText("Published annual financial data is not available.")).toBeVisible();
  await page.screenshot({ path: test.info().outputPath("factsheet-1920x1080.png") });
  await page.goto(`/designer/${companyCode}`);
  const preview = page.frameLocator(`iframe[title="${companyCode} live factsheet preview"]`);
  await expect(preview.locator(".ada-layout")).toBeVisible();
  await expect(preview.getByRole("cell", { name: initialPeriod })).toBeVisible();
  await expect(preview.getByText("Market data is not configured for this company.", { exact: true }).first()).toBeVisible();
  await expect(preview.locator('[data-chart="annual-revenue"] .highcharts-root')).toBeVisible();
  await expect(preview.locator('[data-chart="annual-revenue"] .highcharts-title')).toContainText("Revenue by year");
  await page.setViewportSize({ width: 1440, height: 900 });
  await page.screenshot({ path: test.info().outputPath("factsheet-1440x900.png") });
  await page.getByRole("button", { name: "Tablet viewport" }).click();
  await expect.poll(() => page.locator(`iframe[title="${companyCode} live factsheet preview"]`).evaluate(element => element.clientWidth)).toBe(768);
  await page.getByRole("button", { name: "Mobile viewport" }).click();
  await expect.poll(() => page.locator(`iframe[title="${companyCode} live factsheet preview"]`).evaluate(element => element.clientWidth)).toBe(390);
  await page.getByRole("button", { name: "Desktop viewport" }).click();

  const reference = Buffer.from("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jvYkAAAAASUVORK5CYII=", "base64");
  await page.getByLabel("Screenshot").setInputFiles({ name: "poc-demo-reference.png", mimeType: "image/png", buffer: reference });
  await page.getByLabel("Design request").fill("PoC demonstration request for a financial design");
  await page.getByRole("button", { name: "Build", exact: true }).last().click();
  await expect(page.getByText(/OpenRouter is not configured/i).first()).toBeVisible();

  await publishDesign(page);
  const firstRelease = await loadRelease(page.request);
  const snippet = page.getByRole("textbox", { name: "Embeddable iframe snippet" });
  await expect(snippet).toHaveValue(new RegExp(`/embed/${companyCode}/en`));

  const publicContext = await browser.newContext({ baseURL });
  try {
    const publicPage = await publicContext.newPage();
    publicPage.on("pageerror", error => pageErrors.push(error.message));
    const fixtureHost = "/poc-test-embed-host";
    const iframeMarkup = await snippet.inputValue();
    await publicPage.route(`**${fixtureHost}`, route => route.fulfill({
      contentType: "text/html",
      body: `<!doctype html><title>PoC iframe test host</title>${iframeMarkup}`,
    }));
    await publicPage.goto(fixtureHost);
    const publicFrame = publicPage.frameLocator("iframe");
    await expect(publicFrame.getByRole("cell", { name: initialPeriod, exact: true })).toBeVisible();
    const iframeElement = publicPage.locator("iframe");
    await expect(iframeElement).not.toHaveAttribute("height", "600");
    const height = await iframeElement.getAttribute("height");
    await publicPage.evaluate(() => {
      const data = { type: "factsheet.resize", height: 49_999 };
      window.dispatchEvent(new MessageEvent("message", { origin: window.location.origin, source: window, data }));
      window.dispatchEvent(new MessageEvent("message", {
        origin: "https://untrusted.example",
        source: document.querySelector("iframe")?.contentWindow,
        data,
      }));
    });
    await expect(iframeElement).toHaveAttribute("height", height ?? "");

    await page.getByRole("tab", { name: "Code", exact: true }).click();
    await page.getByRole("tab", { name: "template.scriban" }).click();
    await page.locator(".monaco-editor .view-lines").first().click();
    await page.keyboard.press("ControlOrMeta+A");
    await page.keyboard.insertText(`<main><h1>${revisedHeading}</h1>{{ for row in financial.datasets.annual.data.rows }}<p>{{ row.period }} · {{ row.revenue }} · {{ row.eps }}</p>{{ end }}</main>`);
    await page.getByRole("button", { name: "Save draft", exact: true }).click();
    await expect(page.getByText("Draft is saved", { exact: true })).toBeVisible();
    await page.getByRole("tab", { name: "Preview" }).click();
    await expect(preview.getByRole("heading", { name: revisedHeading })).toBeVisible();
    await expect(publicFrame.getByRole("heading", { name: revisedHeading })).toHaveCount(0);
    await publishDesign(page);
    const revisedRelease = await loadRelease(page.request);
    expect(revisedRelease.designVersion).not.toBe(firstRelease.designVersion);
    expect(revisedRelease.datasetVersions).toEqual(firstRelease.datasetVersions);
    await publicPage.reload();
    await expect(publicFrame.getByRole("heading", { name: revisedHeading })).toBeVisible();

    await page.goto(`/data/${companyCode}`);
    await editor.fill(JSON.stringify({ rows: [{ period: updatedPeriod, revenue: 202, eps: 2.5 }] }));
    await publishDataset(page);
    const dataRelease = await loadRelease(page.request);
    expect(dataRelease.designVersion).toBe(revisedRelease.designVersion);
    expect(dataRelease.datasetVersions.annual).not.toBe(firstRelease.datasetVersions.annual);
    await publicPage.reload();
    await expect(publicFrame.getByText("PoC demonstration 2026 · 202 · 2.5")).toBeVisible();

    await page.goto(`/designer/${companyCode}`);
    await page.getByRole("tab", { name: "Versions" }).click();
    await page.getByLabel("Design version").selectOption(firstRelease.designVersion);
    await page.getByLabel("Compare with").selectOption(revisedRelease.designVersion);
    await expect(page.getByLabel("Design source comparison")).toBeVisible();
    await page.getByRole("button", { name: "Roll back to selected version" }).click();
    await expect(page.getByRole("status").filter({ hasText: "Restored design version" })).toBeVisible();
    const rolledBack = await loadRelease(page.request);
    expect(rolledBack.designVersion).toBe(firstRelease.designVersion);
    expect(rolledBack.datasetVersions).toEqual(dataRelease.datasetVersions);
    await publicPage.reload();
    await expect(publicFrame.locator(".ada-layout")).toBeVisible();
    await expect(publicFrame.getByRole("cell", { name: updatedPeriod, exact: true })).toBeVisible();

    const anonymousDraft = await publicContext.request.get(`/preview/${companyCode}`);
    expect(anonymousDraft.status()).toBe(401);
    expect(pageErrors).toEqual([]);
  } finally {
    await publicContext.close();
  }
});

test("visual inspector edits the real Scriban draft, chart config, and static sections", async ({ page }) => {
  const visualCode = "VISUAL-POC";
  const previewTitle = `${visualCode} live factsheet preview`;
  await signIn(page, "poc-admin");
  await createCompany(page.request, visualCode, "Visual editing demo company");

  await page.goto(`/data/${visualCode}`);
  const datasetEditor = page.getByRole("textbox", { name: "Dataset JSON" });
  await datasetEditor.fill(JSON.stringify({ rows: [{ period: "Demo FY2025", revenue: 101 }] }));
  await publishDataset(page);

  await page.goto(`/designer/${visualCode}`);
  const preview = page.frameLocator(`iframe[title="${visualCode} live factsheet preview"]`);
  await expect(preview.locator(".ada-layout")).toBeVisible();
  await expect(preview.locator('[data-chart="annual-revenue"] .highcharts-root')).toBeVisible();

  await preview.getByRole("heading", { name: "Annual results" }).click();
  const textField = page.getByLabel("Text content");
  await expect(textField).toHaveValue("Annual results");
  await textField.fill("Demonstration results");
  await textField.press("ControlOrMeta+Enter");
  await expect(preview.getByRole("heading", { name: "Demonstration results" })).toBeVisible();
  const sourceAfterTextEdit = await page.request.get(`/api/designs/${visualCode}`).then(response => response.json() as Promise<{ design: { template: string } }>);
  expect(sourceAfterTextEdit.design.template).toContain("Demonstration results");

  await preview.locator('[data-chart="annual-revenue"]').evaluate(element => element.dispatchEvent(new MouseEvent("click", { bubbles: true })));
  const chartTitle = page.getByLabel("Title");
  await expect(chartTitle).toHaveValue("Revenue by year");
  await chartTitle.fill("Demonstration revenue trend");
  await chartTitle.press("Enter");
  await expect(preview.locator('[data-chart="annual-revenue"] .highcharts-title')).toContainText("Demonstration revenue trend");

  await preview.locator("section.financial-section").evaluate(element => element.dispatchEvent(new MouseEvent("click", { bubbles: true })));
  page.once("dialog", dialog => dialog.accept("Visual notes"));
  await page.getByRole("button", { name: "Add section" }).click();
  await expect(preview.locator('[data-fs-name="Visual notes"]')).toBeVisible();

  const visualNote = preview.locator('[data-fs-name="Visual notes"]').first();
  await visualNote.evaluate(element => element.dispatchEvent(new MouseEvent("click", { bubbles: true })));
  await page.getByRole("button", { name: "Duplicate" }).click();
  await expect(preview.locator('[data-fs-name="Visual notes"]')).toHaveCount(2);
  await preview.locator('[data-fs-name="Visual notes"]').last().evaluate(element => element.dispatchEvent(new MouseEvent("click", { bubbles: true })));
  const beforeMove = await page.locator(`iframe[title="${previewTitle}"]`).getAttribute("src");
  await page.getByRole("button", { name: "Move up" }).click();
  await expect(preview.locator('[data-fs-name="Visual notes"]')).toHaveCount(2);
  await waitForPreviewReload(page, previewTitle, beforeMove);
  await preview.locator('[data-fs-name="Visual notes"]').last().evaluate(element => element.dispatchEvent(new MouseEvent("click", { bubbles: true })));
  page.once("dialog", dialog => dialog.accept());
  await page.getByRole("button", { name: "Delete" }).click();
  await expect(preview.locator('[data-fs-name="Visual notes"]')).toHaveCount(1);

  await preview.locator('[data-fs-name="Visual notes"]').evaluate(element => element.dispatchEvent(new MouseEvent("click", { bubbles: true })));
  await page.getByRole("button", { name: "Hide", exact: true }).click();
  await expect(preview.locator('[data-fs-name="Visual notes"]')).toBeHidden();
  await page.getByRole("button", { name: "Show", exact: true }).click();
  await expect(preview.locator('[data-fs-name="Visual notes"]')).toBeVisible();
  const styleField = page.getByLabel("Background");
  const beforeStyle = await page.locator(`iframe[title="${previewTitle}"]`).getAttribute("src");
  await styleField.fill("#126579");
  await styleField.press("Enter");
  await waitForPreviewReload(page, previewTitle, beforeStyle);
  await expect.poll(() => preview.locator('[data-fs-name="Visual notes"]').evaluate(element => getComputedStyle(element).backgroundColor)).toBe("rgb(18, 101, 121)");

  const persisted = await page.request.get(`/api/designs/${visualCode}`).then(response => response.json() as Promise<{ design: { style: string; charts: string } }>);
  expect(persisted.design.style).toContain("background-color:#126579");
  expect(persisted.design.charts).toContain("Demonstration revenue trend");
});

test("company scoped account can open its own preview and cannot read another workspace", async ({ page }) => {
  await signIn(page, "poc-admin");
  const company = await page.request.get(`/api/companies/${companyCode}`);
  if (company.status() === 404) await createCompany(page.request, companyCode, companyName);
  const otherCompany = await page.request.get("/api/companies/DK-CBG");
  if (otherCompany.status() === 404) await createCompany(page.request, "DK-CBG", "PoC Qomel layout demonstration");
  await page.context().clearCookies();
  await signIn(page, "poc-editor");
  expect((await page.request.get(`/preview/${companyCode}`)).ok()).toBeTruthy();
  expect((await page.request.get("/preview/DK-CBG")).status()).toBe(403);
  expect((await page.request.get("/api/releases/DK-CBG")).status()).toBe(403);
  expect((await page.request.get("/api/datasets/DK-CBG/annual/draft")).status()).toBe(403);
  const scopedList = await page.request.get("/api/companies");
  expect(scopedList.ok()).toBeTruthy();
  const companyCodes = (await scopedList.json() as { companyCode: string }[]).map(item => item.companyCode);
  expect(companyCodes).toEqual([companyCode]);
});
