import { describe, expect, it } from "vitest";
import { parseIndex, parseReport } from "./report";

describe("parseReport", () => {
  it("accepts a version 1 report", () => {
    const r = parseReport({ doppelrun_report: 1, candidate: { label: "x" }, exchanges: 0, findings: [] });
    expect(r.candidate.label).toBe("x");
  });
  it("rejects other versions", () => {
    expect(() => parseReport({ doppelrun_report: 2, findings: [] })).toThrow(/doppelrun_report/);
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
