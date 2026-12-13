# Roadmap

One small feature about every two weeks. Each episode answers one question about building AI agents,
and the feature is the evidence. The order may change.

| # | Question | Feature | Status | Tag |
|---|---|---|---|---|
| 1 | What does an MCP server actually do, and who is the agent? | Policy API, MCP server, two agents and the demo video | Published | `ep-01-what-is-mcp` |
| 2 | Why isn't "ask before cancelling" in the prompt enough? | Approval gate enforced in code | Built (`ApprovalGate.cs`) | `ep-02-approval-gate` |
| 3 | Can a free local model do this job as well as a cloud one? | Evals: a fixed question set run against several models | Planned | |
| 4 | Where do the time and tokens go in one answer? | OpenTelemetry tracing | Planned | |
| 5 | Whose permissions does an agent act with? | Sign-in and per-user entitlements | Planned | |
| 6 | What happens when an agent files the same claim twice? | Idempotency keys and an audit log | Planned | |
| 7 | Can a customer's text hijack the agent? | Prompt injection through a claim description, and defences | Planned | |
| 8 | When do you need a tool, and when a document? | Policy wording search (RAG) | Planned | |
| 9 | What do you gain and lose by dropping the hand-written MCP server? | Azure API Management as the MCP server | Planned | |
| 10 | Do you need more than one agent? | Multi-agent claims triage | Planned | |

## Finishing an episode

1. The solution builds without warnings and `tests/smoke-test.ps1` runs.
2. The README covers the new feature, and the table above is up to date.
3. The commit is tagged `ep-NN-short-name`, and the post links to that tag.
