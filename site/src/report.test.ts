import { readFileSync } from "node:fs";
import { join } from "node:path";
import { describe, expect, it } from "vitest";
import { niceStep } from "./chart";
import { describeChange, groupByEndpoint, headline, parseIndex, parseReport, totals } from "./report";

const demo = parseReport(JSON.parse(readFileSync(join(__dirname, "../public/demo/report.json"), "utf8")));

describe("parseReport", () => {
  it("accepts the committed end-to-end report", () => {
    expect(demo.exchanges).toBe(300);
    expect(demo.candidate.label).toBe("v2.0.0-rc1");
  });
  it("rejects other versions and malformed findings", () => {
    expect(() => parseReport({ doppelrun_report: 2, findings: [] })).toThrow(/doppelrun_report/);
    expect(() =>
      parseReport({
        doppelrun_report: 1,
        candidate: { label: "x" },
        exchanges: 1,
        findings: [{ endpoint: "/", kind: "vibes", signature: "s", examples: [] }],
      }),
    ).toThrow(/finding 0/);
  });
});

describe("groupByEndpoint", () => {
  it("hides noise unless asked, and keeps clean endpoints", () => {
    const quiet = groupByEndpoint(demo, false);
    expect(quiet.map((g) => g.endpoint)).toEqual([
      "/orders",
      "/orders/{id:int}",
      "/products",
      "/products/{id:int}",
    ]);
    expect(quiet.find((g) => g.endpoint === "/orders/{id:int}")?.findings).toEqual([]);
    expect(quiet.find((g) => g.endpoint === "/orders/{id:int}")?.noisy).toBe(1);
    const loud = groupByEndpoint(demo, true);
    expect(loud.find((g) => g.endpoint === "/orders/{id:int}")?.findings[0]?.noisy).toBe(true);
  });
  it("lists regressions before noise", () => {
    const orders = groupByEndpoint(demo, true).find((g) => g.endpoint === "/orders");
    expect(orders?.findings.map((f) => f.noisy)).toEqual([false, false, false, true]);
  });
});

describe("totals and wording", () => {
  it("counts regressions, noise and clean endpoints", () => {
    expect(totals(demo)).toEqual({ regressions: 4, noisy: 2, endpoints: 4, endpointsClean: 2 });
  });
  it("describes changes", () => {
    expect(describeChange({ field: "Total", primary: "3.02", candidate: "3.03" })).toBe("3.02 → 3.03");
    expect(describeChange({ field: "x", primary: null, candidate: '"EUR"' })).toBe('added: "EUR"');
    expect(describeChange({ field: "x", primary: "1" })).toBe("removed: 1");
  });
  it("turns signatures into headlines", () => {
    const update = demo.findings.find((f) => f.signature === "intent UPDATE Products added");
    expect(update && headline(update)).toBe("UPDATE Products added");
  });
});

describe("parseIndex", () => {
  it("drops entries whose file is not a plain json name", () => {
    const list = parseIndex({
      reports: [
        { file: "a.json", label: "a" },
        { file: "../b.json", label: "b" },
      ],
    });
    expect(list.map((r) => r.file)).toEqual(["a.json"]);
  });
});

describe("niceStep", () => {
  it("rounds up to 1, 2, 2.5 or 5 times a power of ten", () => {
    expect(niceStep(1.86)).toBe(2);
    expect(niceStep(0.3)).toBeCloseTo(0.5);
    expect(niceStep(21)).toBe(25);
    expect(niceStep(7)).toBe(10);
  });
});
