import { s } from "./dom";

export interface LatencyResults {
  requests: number;
  primary_ms: {
    mirrored_p50: number;
    mirrored_p99: number;
    baseline_p50: number;
    baseline_p99: number;
    added_p50: number;
    added_p99: number;
  };
}

/** Grouped bar chart: primary latency at p50 and p99, with and without mirroring. */
export function latencyChart(results: LatencyResults): SVGElement {
  const w = 560;
  const hgt = 260;
  const left = 56;
  const bottom = 40;
  const top = 16;
  const plotH = hgt - top - bottom;
  const p = results.primary_ms;
  const step = niceStep((Math.max(p.mirrored_p99, p.baseline_p99) * 1.15) / 4);
  const ticks = Math.ceil((Math.max(p.mirrored_p99, p.baseline_p99) * 1.15) / step);
  const max = step * ticks;
  const y = (v: number): number => top + plotH - (v / max) * plotH;
  const svg = s("svg", {
    viewBox: `0 0 ${w} ${hgt}`,
    role: "img",
    "aria-labelledby": "latency-title latency-desc",
    class: "chart",
  });
  svg.append(
    s("title", { id: "latency-title" }, "Primary response time with and without mirroring"),
    s(
      "desc",
      { id: "latency-desc" },
      `p50 ${p.baseline_p50} ms without, ${p.mirrored_p50} ms with mirroring; p99 ${p.baseline_p99} ms without, ${p.mirrored_p99} ms with.`,
    ),
  );
  for (let i = 0; i <= ticks; i++) {
    const v = step * i;
    svg.append(
      s("line", { x1: left, x2: w - 8, y1: y(v), y2: y(v), class: "grid" }),
      s(
        "text",
        { x: left - 8, y: y(v) + 4, "text-anchor": "end", class: "tick" },
        String(Number(v.toFixed(2))),
      ),
    );
  }
  svg.append(
    s(
      "text",
      {
        x: 14,
        y: top + plotH / 2,
        transform: `rotate(-90 14 ${top + plotH / 2})`,
        "text-anchor": "middle",
        class: "axis",
      },
      "milliseconds",
    ),
  );
  const groups: [string, number, number][] = [
    ["p50", p.baseline_p50, p.mirrored_p50],
    ["p99", p.baseline_p99, p.mirrored_p99],
  ];
  const slot = (w - left - 8) / groups.length;
  groups.forEach(([label, base, mirrored], i) => {
    const x0 = left + slot * i + slot / 2 - 70;
    for (const [j, v, cls] of [
      [0, base, "bar-base"],
      [1, mirrored, "bar-mirror"],
    ] as const) {
      const x = x0 + j * 72;
      svg.append(
        s("rect", { x, y: y(v), width: 64, height: top + plotH - y(v), class: cls, rx: 3 }),
        s("text", { x: x + 32, y: y(v) - 6, "text-anchor": "middle", class: "value" }, `${v.toFixed(2)}`),
      );
    }
    svg.append(
      s(
        "text",
        { x: x0 + 68, y: hgt - 14, "text-anchor": "middle", class: "axis" },
        `${label} over ${results.requests} requests`,
      ),
    );
  });
  return svg;
}

/** The smallest of 1, 2, 2.5 or 5 times a power of ten that is at least `raw`. */
export function niceStep(raw: number): number {
  const power = 10 ** Math.floor(Math.log10(raw));
  return ([1, 2, 2.5, 5, 10].find((m) => m * power >= raw) ?? 10) * power;
}
