# Documentation index · فهرس التوثيق

Everything about the Hamzet Wasl Backend, grouped by what you want to do. Start from the
[project README](../README.md) for the idea, roles, setup and tests.

## Build a client (Flutter / Web)

| File | What it is |
|---|---|
| [`openapi.json`](openapi.json) | OpenAPI 3.0.4 document, exported from the API and checked by CI |
| [`API_CONTRACT.md`](API_CONTRACT.md) | Full contract: envelopes, error codes, every endpoint group |
| [`FRONTEND_HANDOFF.md`](FRONTEND_HANDOFF.md) | Client guide: auth, OTP, uploads, test data |
| [`REPORT_CONTRACT_MAP.md`](REPORT_CONTRACT_MAP.md) | The 87 endpoints of the product report mapped to this API |
| [`ERD_TO_API_MAP.md`](ERD_TO_API_MAP.md) | Each of the 73 tables mapped to its endpoints |

## Run, test, deploy

| File | What it is |
|---|---|
| [`RUNBOOK.md`](RUNBOOK.md) | Build, run, verify, CI jobs |
| [`RENDER_DEPLOYMENT.md`](RENDER_DEPLOYMENT.md) | Render + Docker deployment and environment variables |
| [`security-manual-steps.md`](security-manual-steps.md) | Security settings to do by hand before deploy and before real users |
| [`DEMO_CHECKLIST.md`](DEMO_CHECKLIST.md) | Preparing and running a demo |

## History and decisions

| File | What it is |
|---|---|
| [`CHANGELOG.md`](CHANGELOG.md) | Contract changes by version (latest first) |
| [`DEVIATIONS.md`](DEVIATIONS.md) | Where the implementation differs from the original requirements, and why |
| [`OPEN_QUESTIONS.md`](OPEN_QUESTIONS.md) | Assumptions and default decisions |
| [`IMPLEMENTATION_ROADMAP.md`](IMPLEMENTATION_ROADMAP.md) | Phase 1 delivery status |

## Assets

[`logo.png`](logo.png) is the full logo (mark and the "همزة وصل" wordmark). [`logo.svg`](logo.svg) is the vector mark only.
Design files (ERD diagrams, Figma export, proposal) are in [`../design`](../design/README.md).

## Facts that must stay in sync

| Fact | Current value | Source of truth |
|---|---|---|
| SQL tables | 73 | `db/Hamzet_Wasl_Schema_v2.sql`, asserted by `SchemaMatchesSqlTests` |
| Tests | 220 unit + 110 integration (3 skipped) | latest CI run |
| API operations | see `openapi.json` | exported by the API, drift-checked in CI |
