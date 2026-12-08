import { defineConfig } from "vite";

// frame-ancestors is ignored (and logged as a console error) inside a <meta> CSP, so it is sent as a real
// header: by the preview server here and by public/_headers in production. The rest of the policy is in index.html.
const FRAME_HEADERS = {
  "Content-Security-Policy": "frame-ancestors 'none'",
  "X-Frame-Options": "DENY",
};

export default defineConfig({
  build: { target: "es2022", assetsInlineLimit: 0, sourcemap: false },
  // The measured results are imported from ../docs/results (committed by the end-to-end test).
  server: { fs: { allow: [".."] } },
  preview: { headers: FRAME_HEADERS },
});
