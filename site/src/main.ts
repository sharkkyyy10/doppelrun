import "@fontsource/inter-tight/latin-400.css";
import "@fontsource/inter-tight/latin-600.css";
import "@fontsource/jetbrains-mono/latin-400.css";
import "./style.css";
import results from "../../docs/results/e2e.json";
import { latencyChart } from "./chart";
import { h } from "./dom";
import { parseIndex, parseReport } from "./report";
import { mountViewer, readReportFile } from "./viewer";

const root = document.documentElement;
const reduce = window.matchMedia("(prefers-reduced-motion: reduce)");
const applyMotion = (): void => root.setAttribute("data-motion", reduce.matches ? "off" : "on");
applyMotion();
reduce.addEventListener("change", applyMotion);

const viewerRoot = document.getElementById("viewer-root");
const pick = document.querySelector<HTMLSelectElement>("[data-testid=report-pick]");
const fileInput = document.querySelector<HTMLInputElement>("[data-testid=report-file]");

if (viewerRoot && pick && fileInput) {
  const viewer = mountViewer(viewerRoot);
  const loadDemo = async (file: string, label: string): Promise<void> => {
    const res = await fetch(`/demo/${file}`);
    if (!res.ok) throw new Error(`could not load ${file} (${res.status})`);
    viewer.show(parseReport(await res.json()), label);
  };
  const openFile = async (file: File): Promise<void> => {
    try {
      viewer.show(await readReportFile(file), file.name);
    } catch (e) {
      viewer.fail(`Could not open ${file.name}: ${e instanceof Error ? e.message : String(e)}`);
    }
  };

  fileInput.addEventListener("change", () => {
    const file = fileInput.files?.[0];
    if (file) void openFile(file);
  });
  viewerRoot.addEventListener("dragover", (e) => {
    e.preventDefault();
    viewerRoot.classList.add("dragging");
  });
  viewerRoot.addEventListener("dragleave", () => viewerRoot.classList.remove("dragging"));
  viewerRoot.addEventListener("drop", (e) => {
    e.preventDefault();
    viewerRoot.classList.remove("dragging");
    const file = e.dataTransfer?.files[0];
    if (file) void openFile(file);
  });

  fetch("/demo/index.json")
    .then((r) => r.json())
    .then(async (index: unknown) => {
      const entries = parseIndex(index);
      for (const e of entries) pick.add(new Option(e.label, e.file));
      pick.addEventListener("change", () => {
        const entry = entries.find((e) => e.file === pick.value);
        if (entry) void loadDemo(entry.file, "demo").catch((e: unknown) => viewer.fail(String(e)));
      });
      if (entries[0]) await loadDemo(entries[0].file, "demo");
    })
    .catch((e: unknown) => viewer.fail(`Could not load the demo report: ${String(e)}`));
}

const measured = document.getElementById("measured-root");
if (measured) {
  const stat = (value: string, label: string): HTMLElement =>
    h(
      "div",
      { class: "stat" },
      h("span", { class: "stat-value" }, value),
      h("span", { class: "stat-label" }, label),
    );
  measured.append(
    h(
      "div",
      { class: "stats", "data-testid": "stats" },
      stat(`${results.exchanges_compared} / ${results.requests}`, "exchanges compared"),
      stat(String(results.candidate_errors), "candidate errors"),
      stat(String(results.regression_findings), "findings for 3 deliberate changes"),
      stat(
        `${results.added_ms.p99_median_of_rounds.toFixed(1)} ms`,
        "added p99 latency on the primary (median of 5 rounds)",
      ),
      stat(`${results.unload_passes}`, "GC passes to verify the unload"),
    ),
    h(
      "figure",
      { class: "chart-figure" },
      latencyChart(results),
      h(
        "figcaption",
        {},
        `Primary latency at the client, ${results.machine}. Grey: mirroring off; green: every request mirrored into v2 and the control twin. Requests are paired: each is sent mirrored, then at once again unmirrored.`,
      ),
    ),
  );
}
