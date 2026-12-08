// Types and pure helpers for Doppelrun report JSON (docs/REPORT_SCHEMA.md, version 1).

export interface ReportIndexEntry {
  file: string;
  label: string;
}

export interface FieldChange {
  field: string;
  primary?: string | null;
  candidate?: string | null;
}

export interface Example {
  exchange_id: string;
  request: string;
  changes: FieldChange[];
  request_body?: string;
  primary_body?: string;
  candidate_body?: string;
}

export type FindingKind = "response" | "intent" | "divergence" | "error";

export interface Finding {
  endpoint: string;
  kind: FindingKind;
  signature: string;
  noisy: boolean;
  count: number;
  examples: Example[];
}

export interface Report {
  doppelrun_report: number;
  candidate: { label: string; sha?: string; scan_findings?: string[]; isolation_not_guaranteed?: boolean };
  exchanges: number;
  stats?: {
    candidate_errors: number;
    exchanges_with_findings: number;
    candidate_p50_ms: number;
    candidate_p95_ms: number;
    primary_p50_ms: number;
  };
  findings: Finding[];
  endpoints?: { endpoint: string; exchanges: number; findings: number }[];
  noise?: { endpoint: string; path: string; observations: number }[];
}

export interface EndpointGroup {
  endpoint: string;
  exchanges: number;
  findings: Finding[];
  noisy: number;
}

const KINDS: readonly FindingKind[] = ["response", "intent", "divergence", "error"];

export function parseIndex(value: unknown): ReportIndexEntry[] {
  if (
    typeof value !== "object" ||
    value === null ||
    !Array.isArray((value as { reports?: unknown }).reports)
  ) {
    throw new Error("index.json must contain a reports array");
  }
  return (value as { reports: ReportIndexEntry[] }).reports.filter(
    (r) => typeof r.file === "string" && /^[\w.-]+\.json$/.test(r.file) && typeof r.label === "string",
  );
}

/** Validates the parts of a report the viewer relies on; throws a readable error otherwise. */
export function parseReport(value: unknown): Report {
  const v = value as Partial<Report> | null;
  if (typeof v !== "object" || v === null || v.doppelrun_report !== 1) {
    throw new Error("not a Doppelrun report (expected doppelrun_report: 1)");
  }
  if (typeof v.candidate?.label !== "string") throw new Error("report has no candidate label");
  if (typeof v.exchanges !== "number") throw new Error("report has no exchange count");
  if (!Array.isArray(v.findings)) throw new Error("report has no findings array");
  v.findings.forEach((f, i) => {
    if (typeof f?.endpoint !== "string" || typeof f.signature !== "string" || !KINDS.includes(f.kind)) {
      throw new Error(`finding ${i} is malformed`);
    }
    if (!Array.isArray(f.examples)) throw new Error(`finding ${i} has no examples`);
  });
  return v as Report;
}

/** Findings grouped by endpoint (sorted), regressions first; noise included only when asked. */
export function groupByEndpoint(report: Report, showNoise: boolean): EndpointGroup[] {
  const exchanges = new Map((report.endpoints ?? []).map((e) => [e.endpoint, e.exchanges]));
  const groups = new Map<string, EndpointGroup>();
  for (const e of report.endpoints ?? []) {
    groups.set(e.endpoint, { endpoint: e.endpoint, exchanges: e.exchanges, findings: [], noisy: 0 });
  }
  for (const f of report.findings) {
    const g = groups.get(f.endpoint) ?? {
      endpoint: f.endpoint,
      exchanges: exchanges.get(f.endpoint) ?? 0,
      findings: [],
      noisy: 0,
    };
    groups.set(f.endpoint, g);
    if (f.noisy) g.noisy++;
    if (!f.noisy || showNoise) g.findings.push(f);
  }
  for (const g of groups.values()) {
    g.findings.sort((a, b) => Number(a.noisy) - Number(b.noisy) || a.signature.localeCompare(b.signature));
  }
  return [...groups.values()].sort((a, b) => a.endpoint.localeCompare(b.endpoint));
}

export interface Totals {
  regressions: number;
  noisy: number;
  endpoints: number;
  endpointsClean: number;
}

export function totals(report: Report): Totals {
  const groups = groupByEndpoint(report, false);
  return {
    regressions: report.findings.filter((f) => !f.noisy).length,
    noisy: report.findings.filter((f) => f.noisy).length,
    endpoints: groups.length,
    endpointsClean: groups.filter((g) => g.findings.length === 0).length,
  };
}

/** Human description of a value change: "19.99 → 20.00", "added: EUR", "removed: true". */
export function describeChange(c: FieldChange): string {
  const has = (x: string | null | undefined): x is string => x !== null && x !== undefined;
  if (has(c.primary) && has(c.candidate)) return `${c.primary} → ${c.candidate}`;
  if (has(c.candidate)) return `added: ${c.candidate}`;
  if (has(c.primary)) return `removed: ${c.primary}`;
  return "no value";
}

/** Splits a signature into its readable parts, e.g. "intent UPDATE Products added". */
export function headline(f: Finding): string {
  switch (f.kind) {
    case "response":
      return f.signature.replace(/^body /, "response body ").replace(/^header /, "response header ");
    case "intent":
      return f.signature.replace(/^intent /, "");
    default:
      return f.signature;
  }
}
