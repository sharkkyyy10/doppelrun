# Report schema, version 1

`GET /_doppelrun/report` and `doppelrun pull` return this JSON. It is written by `Doppelrun.Core.Report.ReportJson`
and checked by `Doppelrun.Core.Report.ReportValidator`. Field names are `snake_case`; enum values are `snake_case`
strings; fields whose value is `null` are omitted.

```jsonc
{
  "doppelrun_report": 1,                 // schema version, always 1 for this layout
  "candidate": {
    "label": "v2.0.0-rc1",              // from doppelrun.json
    "sha": "9f…",                        // optional: SHA-256 of the uploaded zip
    "scan_findings": ["…"],              // IL safety scan results, one line each
    "isolation_not_guaranteed": false    // true when loaded under the Report policy despite I/O findings
  },
  "generated_at": "2026-12-08T10:00:00+00:00", // optional
  "exchanges": 300,                      // exchanges compared
  "stats": {
    "candidate_errors": 0,               // candidate threw or timed out
    "exchanges_with_findings": 112,      // exchanges with at least one non-noisy finding
    "candidate_p50_ms": 1.9,
    "candidate_p95_ms": 4.2,
    "primary_p50_ms": 1.4
  },
  "findings": [
    {
      "endpoint": "/orders",             // route pattern of the endpoint
      "kind": "intent",                  // response | intent | divergence | error
      "signature": "intent INSERT Orders Total changed",
      "noisy": false,                    // true: the control twin shows the same difference
      "count": 37,                       // exchanges showing it
      "first_seen": "…", "last_seen": "…",
      "examples": [                      // at most 3
        {
          "exchange_id": "…",
          "request": "POST /orders",
          "changes": [{ "field": "Total", "primary": "19.99", "candidate": "20.00" }],
          "request_body": "…", "primary_body": "…", "candidate_body": "…"  // each truncated to 2,048 characters
        }
      ]
    }
  ],
  "endpoints": [{ "endpoint": "/orders", "exchanges": 75, "findings": 2 }],
  "noise": [{ "endpoint": "/orders/{id}", "path": "body $.servedAt", "observations": 60 }]
}
```

## Signatures

| Kind | Signature | Example |
|---|---|---|
| response | `status status changed`, `header <name> <kind>`, `body <path pattern> <kind>` | `body $[*].currency added` |
| intent | `intent <VERB> <table> <column> changed`, `intent <VERB> <table> added`, `… removed` | `intent UPDATE Products added` |
| divergence | `divergence <unrecorded\|body_mismatch\|skipped> <call>` | `divergence unrecorded Http GET tax.local/rate?country=DE` |
| error | `error <exception type>` | `error System.TimeoutException` |

`<kind>` is `changed`, `added` or `removed`. Path patterns replace array indices with `[*]`, so one finding covers every
element of an array.

## Noise

A field is masked as noise for an endpoint when the primary and the control twin (the primary's own build, replayed on
the same exchange) disagree on it in at least three exchanges. Noise keys are `<part> <path pattern>` for responses and
`intent <VERB> <table>.<column>` for writes. A finding is `noisy` when every observation of it falls on a masked key.

## Reproducibility

`ReportJson.MaskVolatile` replaces `generated_at`, `first_seen`, `last_seen` and the candidate `sha` (it depends on the
build machine) with `"<masked>"`, every `*_ms` value
with `0`, and every ISO-8601 timestamp inside a string with `<time>`. Two runs of the same deterministic traffic produce
identical masked reports; the end-to-end suite checks this against `site/public/demo/report.json`.
