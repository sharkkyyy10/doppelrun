import { h } from "./dom";
import {
  type Example,
  type Finding,
  groupByEndpoint,
  headline,
  parseReport,
  type Report,
  totals,
} from "./report";

const KIND_LABEL: Record<Finding["kind"], string> = {
  response: "response",
  intent: "write / call",
  divergence: "divergence",
  error: "error",
};

export interface Viewer {
  show(report: Report, source: string): void;
  fail(message: string): void;
}

/** Mounts the report viewer into `root`. */
export function mountViewer(root: HTMLElement): Viewer {
  const status = h(
    "p",
    { class: "viewer-status", "data-testid": "viewer-status", "aria-live": "polite" },
    "Loading the demo report…",
  );
  const noise = h("input", { type: "checkbox", id: "show-noise", "data-testid": "show-noise" });
  const toolbar = h(
    "div",
    { class: "viewer-toolbar" },
    h("label", { for: "show-noise", class: "toggle" }, noise, " Show findings masked as noise"),
  );
  const body = h("div", { class: "viewer-body", "data-testid": "viewer-body" });
  root.append(status, toolbar, body);

  let current: Report | null = null;
  let source = "";
  const render = (): void => {
    if (!current) return;
    const report = current;
    const t = totals(report);
    status.textContent = `${source}: ${report.candidate.label} · ${report.exchanges} exchanges compared · ${t.regressions} findings · ${t.noisy} masked as noise`;
    status.dataset.findings = String(t.regressions);
    body.replaceChildren(
      ...groupByEndpoint(report, noise.checked).map((g) =>
        endpointCard(g.endpoint, g.exchanges, g.findings, g.noisy),
      ),
    );
    if (report.candidate.isolation_not_guaranteed) {
      body.prepend(
        h(
          "p",
          { class: "warning", role: "note" },
          "Isolation not guaranteed: this candidate was loaded although the IL scan found I/O that bypasses dependency injection.",
        ),
      );
    }
  };
  noise.addEventListener("change", render);

  return {
    show(report, from) {
      current = report;
      source = from;
      render();
    },
    fail(message) {
      status.textContent = message;
      status.dataset.findings = "";
    },
  };
}

function endpointCard(endpoint: string, exchanges: number, findings: Finding[], noisy: number): HTMLElement {
  const clean = findings.every((f) => f.noisy);
  return h(
    "section",
    { class: `endpoint${clean ? " clean" : ""}`, "data-endpoint": endpoint },
    h(
      "header",
      {},
      h("h4", {}, h("code", {}, endpoint)),
      h(
        "span",
        { class: "endpoint-meta" },
        `${exchanges} exchanges · `,
        clean
          ? h("span", { class: "same" }, "same")
          : h("span", { class: "diverged" }, `${findings.filter((f) => !f.noisy).length} diverged`),
        noisy > 0 ? ` · ${noisy} masked` : "",
      ),
    ),
    ...findings.map(findingRow),
  );
}

function findingRow(f: Finding): HTMLElement {
  const details = h(
    "details",
    { class: `finding${f.noisy ? " noisy" : ""}`, "data-signature": f.signature },
    h(
      "summary",
      {},
      h("span", { class: `kind kind-${f.kind}` }, f.noisy ? "noise" : KIND_LABEL[f.kind]),
      h("span", { class: "sig" }, headline(f)),
      h("span", { class: "count" }, `${f.count}×`),
    ),
  );
  details.addEventListener(
    "toggle",
    () => {
      if (details.open && details.childElementCount === 1) details.append(...f.examples.map(exampleBlock));
    },
    { once: false },
  );
  return details;
}

function exampleBlock(e: Example): HTMLElement {
  const rows = e.changes.map((c) =>
    h(
      "tr",
      {},
      h("th", { scope: "row" }, c.field),
      h("td", { class: "from" }, c.primary ?? "∅"),
      h("td", { class: "to" }, c.candidate ?? "∅"),
    ),
  );
  return h(
    "div",
    { class: "example" },
    h(
      "p",
      { class: "example-request" },
      h("code", {}, e.request),
      h("span", { class: "muted" }, ` · exchange ${e.exchange_id.slice(-6)}`),
    ),
    rows.length
      ? h(
          "table",
          { class: "changes" },
          h("caption", { class: "visually-hidden" }, "Changed values, primary then candidate"),
          h(
            "thead",
            {},
            h(
              "tr",
              {},
              h("th", { scope: "col" }, "field"),
              h("th", { scope: "col" }, "v1 (primary)"),
              h("th", { scope: "col" }, "v2 (candidate)"),
            ),
          ),
          h("tbody", {}, ...rows),
        )
      : null,
    e.request_body ? body("request body", e.request_body) : null,
    e.primary_body !== undefined && e.candidate_body !== undefined && e.primary_body !== e.candidate_body
      ? h(
          "div",
          { class: "bodies" },
          body("v1 response", e.primary_body),
          body("v2 response", e.candidate_body),
        )
      : null,
  );
}

function body(title: string, text: string): HTMLElement {
  return h(
    "figure",
    { class: "body" },
    h("figcaption", {}, title),
    h("pre", { tabindex: "0" }, pretty(text)),
  );
}

function pretty(text: string): string {
  try {
    return JSON.stringify(JSON.parse(text), null, 2);
  } catch {
    return text;
  }
}

/** Reads a report from a user-chosen file (nothing leaves the browser). */
export async function readReportFile(file: File): Promise<Report> {
  if (file.size > 20 * 1024 * 1024) throw new Error("that file is larger than 20 MB");
  return parseReport(JSON.parse(await file.text()));
}
