// Render public/og.png (1200x630) in the site identity. Run: node scripts/og.mjs
import { readFileSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";
import { chromium } from "@playwright/test";

const here = dirname(fileURLToPath(import.meta.url));
const root = join(here, "..");
const font = (p) => readFileSync(join(root, "node_modules", p)).toString("base64");
const display = font("@fontsource/inter-tight/files/inter-tight-latin-600-normal.woff2");
const mono = font("@fontsource/jetbrains-mono/files/jetbrains-mono-latin-400-normal.woff2");
const rows = [
  "GET  /products        200",
  "SELECT Products      ✓",
  "POST /orders         201",
  "INSERT Orders        ✓",
];
const left = rows.map((r, i) => `<text x="80" y="${380 + i * 44}">${r}</text>`).join("");
const right = rows
  .map((r, i) => {
    const diverged = i === 3;
    const label = diverged ? "UPDATE Products      +" : r;
    return `<text x="650" y="${380 + i * 44}" fill="${diverged ? "#FF7A6B" : "#C9CED6"}">${label}</text>`;
  })
  .join("");
const html = `<!doctype html><html><head><style>
@font-face{font-family:D;src:url(data:font/woff2;base64,${display})}
@font-face{font-family:M;src:url(data:font/woff2;base64,${mono})}
body{margin:0;width:1200px;height:630px;background:#0F1115;color:#E8EBF0;font-family:D}
.k{font:22px M;color:#7CF29A;position:absolute;left:80px;top:64px;letter-spacing:.04em}
h1{position:absolute;left:80px;top:104px;width:1040px;font-size:60px;line-height:1.1;margin:0}
svg{position:absolute;left:0;top:0;font:22px M;fill:#C9CED6}
svg text{white-space:pre}
</style></head><body>
<svg width="1200" height="630">
<defs><linearGradient id="m" x1="0" x2="0" y1="0" y2="1"><stop offset="0" stop-color="#5A616C"/><stop offset="1" stop-color="#1B1F26"/></linearGradient></defs>
<rect x="598" y="330" width="4" height="230" fill="url(#m)"/>${left}${right}</svg>
<div class="k">DOPPELRUN</div>
<h1>See what v2 would have written to your database before v2 exists in production.</h1>
</body></html>`;
const browser = await chromium.launch();
const page = await browser.newPage({ viewport: { width: 1200, height: 630 } });
await page.setContent(html);
await page.screenshot({ path: join(root, "public/og.png") });
await browser.close();
