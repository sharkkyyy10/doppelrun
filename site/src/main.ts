import "@fontsource/inter-tight/latin-600.css";
import "@fontsource/jetbrains-mono/latin-400.css";
import "./style.css";
import { parseIndex, parseReport } from "./report";

const root = document.documentElement;
const reduce = window.matchMedia("(prefers-reduced-motion: reduce)");
const applyMotion = (): void => root.setAttribute("data-motion", reduce.matches ? "off" : "on");
applyMotion();
reduce.addEventListener("change", applyMotion);

const pick = document.querySelector<HTMLSelectElement>("[data-testid=report-pick]");
const status = document.querySelector<HTMLElement>("[data-testid=viewer-status]");

async function load(file: string): Promise<void> {
  if (!status) return;
  const res = await fetch(`/demo/${file}`);
  const report = parseReport(await res.json());
  status.textContent = `${report.candidate.label}: ${report.findings.length} findings over ${report.exchanges} exchanges`;
}

async function start(): Promise<void> {
  if (!pick || !status) return;
  const entries = parseIndex(await (await fetch("/demo/index.json")).json());
  for (const e of entries) pick.add(new Option(e.label, e.file));
  pick.addEventListener("change", () => void load(pick.value));
  if (entries[0]) await load(entries[0].file);
}

start().catch((e: unknown) => {
  if (status) status.textContent = `Could not load the demo report: ${String(e)}`;
});
