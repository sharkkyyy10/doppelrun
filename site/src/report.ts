// Types and parsing for Doppelrun report JSON (docs/REPORT_SCHEMA.md).

export interface ReportIndexEntry {
  file: string;
  label: string;
}

export interface Report {
  doppelrun_report: number;
  candidate: { label: string };
  exchanges: number;
  findings: unknown[];
}

export function parseIndex(value: unknown): ReportIndexEntry[] {
  if (
    typeof value !== "object" ||
    value === null ||
    !Array.isArray((value as { reports?: unknown }).reports)
  ) {
    throw new Error("index.json must contain a reports array");
  }
  return (value as { reports: ReportIndexEntry[] }).reports.filter(
    (r) => typeof r.file === "string" && /^[\w.-]+\.json$/.test(r.file),
  );
}

export function parseReport(value: unknown): Report {
  const v = value as Partial<Report> | null;
  if (typeof v !== "object" || v === null || v.doppelrun_report !== 1) {
    throw new Error("not a Doppelrun report (expected doppelrun_report: 1)");
  }
  if (!Array.isArray(v.findings)) throw new Error("report has no findings array");
  return v as Report;
}
