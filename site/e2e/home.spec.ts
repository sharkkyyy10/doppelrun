import AxeBuilder from "@axe-core/playwright";
import { expect, type Page, test } from "@playwright/test";

async function ready(page: Page): Promise<void> {
  await page.goto("/");
  await expect(page.getByTestId("viewer-status")).toContainText("findings");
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

test("the report viewer responds to the report picker", async ({ page }) => {
  await ready(page);
  const pick = page.getByTestId("report-pick");
  await pick.selectOption({ index: 0 });
  await expect(page.getByTestId("viewer-status")).toContainText("exchanges");
});

test("axe finds no serious or critical violations", async ({ page }) => {
  await ready(page);
  const results = await new AxeBuilder({ page }).analyze();
  const bad = results.violations.filter((v) => v.impact === "serious" || v.impact === "critical");
  expect(bad.map((v) => `${v.id}: ${v.help} (${v.nodes.map((n) => n.target).join(", ")})`)).toEqual([]);
});

test("reduced motion turns animation off", async ({ browser }) => {
  const context = await browser.newContext({ reducedMotion: "reduce" });
  const page = await context.newPage();
  await page.goto("http://localhost:4321/");
  await expect(page.locator("html")).toHaveAttribute("data-motion", "off");
  await context.close();
});
