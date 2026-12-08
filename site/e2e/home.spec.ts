import { readdirSync, readFileSync, statSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";
import { gzipSync } from "node:zlib";
import AxeBuilder from "@axe-core/playwright";
import { expect, type Page, test } from "@playwright/test";

const here = dirname(fileURLToPath(import.meta.url));

async function ready(page: Page): Promise<void> {
  await page.goto("/");
  await expect(page.getByTestId("viewer-status")).toContainText("300 exchanges compared");
}

test("home page loads with no console errors and no failed requests", async ({ page }) => {
  const errors: string[] = [];
  const failed: string[] = [];
  page.on("console", (m) => {
    if (m.type() === "error") errors.push(m.text());
  });
  page.on("pageerror", (e) => errors.push(e.message));
  page.on("requestfailed", (r) => failed.push(r.url()));
  page.on("response", (r) => {
    if (r.status() >= 400) failed.push(`${r.status()} ${r.url()}`);
  });
  await ready(page);
  await page.waitForLoadState("networkidle");
  expect(errors).toEqual([]);
  expect(failed).toEqual([]);
});

test("title starts with Doppelrun", async ({ page }) => {
  await page.goto("/");
  expect(await page.title()).toMatch(/^Doppelrun/);
});

test("the report viewer shows the end-to-end findings and expands a finding into its changed values", async ({
  page,
}) => {
  await ready(page);
  await expect(page.getByTestId("viewer-status")).toHaveAttribute("data-findings", "4");
  const finding = page.locator("details[data-signature='intent INSERT Orders Total changed']");
  await finding.locator("summary").click();
  const row = finding.locator("table.changes tbody tr").first();
  await expect(row.locator("th")).toHaveText("Total");
  const before = Number(await row.locator("td.from").textContent());
  const after = Number(await row.locator("td.to").textContent());
  expect(Math.round(Math.abs(after - before) * 100)).toBe(1);
  await expect(page.locator("[data-endpoint='/products/{id:int}'] .same")).toHaveText("same");
});

test("noise is hidden until asked for, then shown dimmed", async ({ page }) => {
  await ready(page);
  const served = page.locator("details[data-signature='body $.servedAt changed']");
  await expect(served).toHaveCount(0);
  await page.getByTestId("show-noise").check();
  await expect(served).toHaveCount(1);
  await expect(served).toHaveClass(/noisy/);
});

test("a report file from the user's machine is opened locally", async ({ page }) => {
  await ready(page);
  const requests: string[] = [];
  page.on("request", (r) => requests.push(r.url()));
  const report = JSON.parse(readFileSync(join(here, "../public/demo/report.json"), "utf8"));
  report.candidate.label = "my-local-build";
  await page.getByTestId("report-file").setInputFiles({
    name: "report.json",
    mimeType: "application/json",
    buffer: Buffer.from(JSON.stringify(report)),
  });
  await expect(page.getByTestId("viewer-status")).toContainText("report.json: my-local-build");
  expect(requests).toEqual([]);
  await page
    .getByTestId("report-file")
    .setInputFiles({ name: "bad.json", mimeType: "application/json", buffer: Buffer.from("{}") });
  await expect(page.getByTestId("viewer-status")).toContainText("Could not open bad.json");
});

test("measured results come from the committed result file and the chart is labelled", async ({ page }) => {
  await ready(page);
  const results = JSON.parse(readFileSync(join(here, "../../docs/results/e2e.json"), "utf8"));
  await expect(page.getByTestId("stats")).toContainText(
    `${results.exchanges_compared} / ${results.requests}`,
  );
  await expect(page.locator("svg.chart")).toContainText("milliseconds");
  await expect(page.locator("svg.chart title")).toHaveText(/Primary response time/);
});

test("axe finds no serious or critical violations", async ({ page }) => {
  await ready(page);
  await page.locator("details.finding summary").first().click();
  const results = await new AxeBuilder({ page }).analyze();
  const bad = results.violations.filter((v) => v.impact === "serious" || v.impact === "critical");
  expect(bad.map((v) => `${v.id}: ${v.help} (${v.nodes.map((n) => n.target).join(", ")})`)).toEqual([]);
});

test("reduced motion turns animation off", async ({ browser }) => {
  const context = await browser.newContext({ reducedMotion: "reduce" });
  const page = await context.newPage();
  await page.goto("http://localhost:4321/");
  await expect(page.locator("html")).toHaveAttribute("data-motion", "off");
  const animation = await page.locator(".row.r1").evaluate((el) => getComputedStyle(el).animationName);
  expect(animation).toBe("none");
  await context.close();
});

test("the page fits a 360px-wide screen", async ({ browser }) => {
  const context = await browser.newContext({ viewport: { width: 360, height: 740 } });
  const page = await context.newPage();
  await page.goto("http://localhost:4321/");
  await expect(page.getByTestId("viewer-status")).toContainText("exchanges compared");
  await page.locator("details.finding summary").first().click();
  const overflow = await page.evaluate(() => document.documentElement.scrollWidth - window.innerWidth);
  expect(overflow).toBeLessThanOrEqual(0);
  await context.close();
});

test("initial JavaScript stays within 250 kB gzip", () => {
  const dir = join(here, "../dist/assets");
  const js = readdirSync(dir).filter((f) => f.endsWith(".js"));
  const total = js.reduce((sum, f) => sum + gzipSync(readFileSync(join(dir, f))).length, 0);
  expect(js.length).toBeGreaterThan(0);
  expect(total).toBeLessThan(250 * 1024);
  expect(statSync(join(dir, js[0] ?? "")).size).toBeGreaterThan(0);
});
