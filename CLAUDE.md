# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## What this is

A local proof of concept: an insurance policy admin REST API (`src/PolicyAdmin.Api`) and a separate MCP server (`src/PolicyAdmin.Mcp`) that exposes the API's operations as MCP tools. The MCP server stands in for what Azure APIM's "Expose an API as an MCP server" would generate, so the eventual plan is to import the API into APIM and drop `PolicyAdmin.Mcp`. All data is fictional. It is also a public learning aid that grows one episode at a time: `ROADMAP.md` lists the episodes, and each finished one is tagged `ep-NN-name`.

Two agent clients for trying the MCP server live alongside it. Neither is required by the API or the MCP server:
- `src/PolicyAdmin.TestUi`: a Blazor chat UI that can use either agent: the **Claude Code CLI**, or the **local Ollama agent**.
- `src/PolicyAdmin.Agent`: a console front end for the **local Ollama agent**.

The local agent itself is in `src/PolicyAdmin.AgentCore`, a class library shared by both clients.

## Commands

.NET 10 SDK (pinned in `global.json`). The API and MCP server must both be running, in separate terminals, before either agent client is started:

```powershell
dotnet run --project src/PolicyAdmin.Api     # http://localhost:5080, OpenAPI at /openapi/v1.json
dotnet run --project src/PolicyAdmin.Mcp     # http://localhost:5090/mcp (Streamable HTTP)
dotnet run --project src/PolicyAdmin.TestUi  # optional chat UI, http://localhost:5100 (needs `claude` signed in and/or Ollama)
dotnet run --project src/PolicyAdmin.Agent   # optional console agent (needs Ollama on :11434 and `ollama pull gpt-oss:20b`)
dotnet build PolicyAdminPoC.slnx
```

`PolicyAdmin.Agent` is interactive: it reads questions, and `y`/`n` for write approvals, from stdin. It echoes piped input, so a scripted run reads like a transcript, e.g. `"Cancel MOT-200871 from tomorrow, vehicle sold`ny`nexit" | dotnet run --project src/PolicyAdmin.Agent`. Pick another model with `-- --model <name>`, which must support tool calling.

There is no unit test project. The only test is an end-to-end smoke test that speaks raw MCP JSON-RPC (initialize, tools/list, tools/call) to the running MCP server:

```powershell
pwsh tests/smoke-test.ps1                  # reads, one FileClaim, one expected error (Lapsed policy)
pwsh tests/smoke-test.ps1 -IncludeCancel   # also cancels MOT-200990
```

The smoke test writes to the real database. Reset data by stopping the API and deleting `src/PolicyAdmin.Api/policyadmin.db*`.

Ports and the API base URL can be overridden on the command line, e.g. `-- --Urls http://localhost:5180 "--ConnectionStrings:PolicyDb=Data Source=$env:TEMP\demo.db"` and `-- --PolicyApi:BaseUrl http://localhost:5180` (see `demo-video/README.md`).

## Architecture

```
MCP client ──MCP/HTTP──▶ PolicyAdmin.Mcp :5090/mcp ──HTTP/JSON──▶ PolicyAdmin.Api :5080 ──EF Core──▶ SQLite
```

- **The API knows nothing about MCP.** It is minimal APIs in a single `Program.cs` (endpoints plus request/response records at the bottom), with EF Core entities in `Data/Domain.cs` and the DbContext plus seed data in `Data/PolicyDb.cs`. All business validation (Active-only, loss date within policy period, cancellation date range, pro-rata refund) lives here and is returned as ProblemDetails (404/409/400 validation).
- **The MCP server is a thin pass-through.** `PolicyTools.cs` has one method per tool, mapped 1:1 to an API operation with the same name as the OpenAPI operationId (`SearchPolicies`, `GetPolicy`, `FileClaim`, `CancelPolicy`). Tools return the API's JSON unchanged; non-2xx responses become an `McpException` carrying the problem-details body so the model can see why a call failed. Don't duplicate validation in the MCP layer. The server runs stateless (`Stateless = true`), like a gateway-fronted server.
- **Tool metadata is the "prompt".** The `[Description]` attributes and the `ReadOnly`/`Destructive`/`Idempotent` hints in `PolicyTools.cs` are what the model reads, and they are mirrored in the API's `WithSummary`/`WithDescription`/`[Description]` OpenAPI metadata (which is what APIM would import). When changing an operation, keep both sides and the README's operations table in sync. Server-level guidance is `ServerInstructions` in `src/PolicyAdmin.Mcp/Program.cs`.
- **Parameter types differ by layer on purpose:** the MCP tools take dates and enums as strings, and the API binds them to `DateOnly` and enums (serialized as strings via `JsonStringEnumConverter`).
- **Every agent path gates tools on the MCP annotations.** The `ReadOnly`/`Destructive` hints in `PolicyTools.cs` decide what runs without asking: in the local agent through `ApprovalGate`, and in the Test UI's Claude Code path through `McpProbe` and the write-tools switch. Changing a hint changes behaviour everywhere.
- **"Confirm before writing" is stated in three places:** `ServerInstructions` in the MCP server, the Test UI's `ClaudeCli:DefaultSystemPrompt`, and `PolicyAgent.DefaultInstructions` in AgentCore. Only the local agent enforces it in code: the console asks `y`/`n`, and the Test UI shows Approve/Decline. The Test UI's Claude Code path either refuses writes or allows them without asking.

### Local agent (`src/PolicyAdmin.AgentCore`, used by `PolicyAdmin.Agent` and the Test UI)

`PolicyAgent.ConnectAsync` uses `ModelContextProtocol`'s `McpClient` for `tools/list`. It wraps each `McpClientTool` in `ApprovalGate`, a `DelegatingAIFunction`, and passes the tools to an OllamaSharp `IChatClient` built with `UseFunctionInvocation` (at most 8 tool iterations per question), which runs the tool-call loop. The host supplies an `IToolCallObserver`. It's told about every call, and `ApproveAsync` is asked only for tools that aren't read-only. A declined call returns `ToolDecision.MessageToModel` as the tool result instead of running. `RunAsync` appends the turn's updates, including tool calls and results, to the caller's history in a `finally`, so a follow-up such as "yes, go ahead" has the context it needs. `BuildSystemPrompt(instructions)` always adds today's date, a calendar of the past and coming week, and the MCP server's instructions after the instructions. Small local models get relative dates ("on Tuesday", "next Monday") wrong without the calendar. `ApprovalGate` gets the call id and iteration from `FunctionInvokingChatClient.CurrentContext`, and reads a `CallToolResult` JSON's `isError` to flag errors.

`PolicyAdmin.Agent/Program.cs` is only the console front end (`ConsoleApprovals` and `Ui`). Its settings (Ollama URL, model, `NumCtx`, default 16k) are in its `appsettings.json`.

### Test UI (`src/PolicyAdmin.TestUi`, http://localhost:5100)

A Blazor Web App (interactive server, all on `Components/Pages/Home.razor`) with two runners that both yield `AgentEvent` records (`Services/AgentEvents.cs`). The page handles both the same way. The agent and the local model can't change once a chat has started.

**Local runner.** `Services/LocalAgentRunner.cs` runs AgentCore in-process. Tool calls, and their approvals, happen inside the model's streaming loop, so the agent runs on a background task and writes events to a `Channel`. A write call raises `ApprovalRequested` carrying a `TaskCompletionSource<bool>`, which the page's Approve/Decline buttons complete. With write tools off, the observer declines immediately without asking. The local chat history (`List<ChatMessage>`) lives in the page, and the system prompt is added on the first turn only. Its settings are in the `LocalAgent` config section. Ollama status and models come from `/api/version` and `/api/tags`; embedding models are filtered out.

**Claude Code runner.** `Services/ClaudeCliRunner.cs` uses the **Claude Code CLI**, not the Claude API. It starts one `claude -p --output-format stream-json --verbose` process per chat message, writes the prompt to stdin, and parses the JSON lines into events. Things to know when changing it:

- Multi-turn works through the CLI's session store: the first message passes `--session-id <guid>`, and later ones pass `--resume <guid>`. Resuming only works while the working directory stays the same (`%TEMP%\PolicyAdmin.TestUi`, where `mcp.json` is also written).
- The CLI is isolated on purpose: `--tools ""`, `--strict-mcp-config`, `--setting-sources ""`, `--disable-slash-commands`. With `--permission-prompts none`, any tool not listed in `--allowedTools` is refused automatically, and the stream emits a `system`/`permission_denied` event followed by an error `tool_result`. With write tools off, `--allowedTools` lists the tools marked read-only. With them on, it allows the whole server (`mcp__policy-admin`).
- `--system-prompt` is only sent on a chat's first message. The CLI records it and reuses it on resume.
- `ANTHROPIC_API_KEY` is removed from the child environment unless `ClaudeCli:PassApiKey` is true, so runs use the subscription sign-in.
- Stream-json field names used: `system/init` (`session_id`, `mcp_servers[].status`), `assistant` content blocks `text`/`tool_use`, `user` content blocks `tool_result` (`is_error`), and `result` (`total_cost_usd`, `num_turns`, `duration_ms`). Capture real output with the same flags to check a change.
Things to know about the page as a whole:

- `Services/McpProbe.cs` speaks raw MCP JSON-RPC (`initialize` and `tools/list`) to the server every 10 s. It drives the header status, the Tools tab, the read/write/destructive tags (from `readOnlyHint`/`destructiveHint`), and which tools are allowed when write tools are off. `ClaudeCli:ReadOnlyTools` is only a fallback.
- `Program.cs` calls `UseStaticWebAssets()` because there's no launchSettings.json, so `dotnet run` starts in Production, where `_framework/blazor.web.js` would otherwise return 500. Without it the page renders but is never interactive.
- Enter-to-send is handled by Blazor's `@onkeydown`. `chat.js` only stops Enter from adding a new line. Don't go back to clicking the Send button from JS: that races the `oninput` binding when text has just been pasted.
- Rebuilding fails with a locked `PolicyAdmin.TestUi.exe` while the app is running.

## Gotchas

- **Database schema uses `EnsureCreated`, not migrations**, and seeding only runs when the DB is empty. After changing entities or seed data, delete `policyadmin.db*` so it is recreated.
- **The SQLite path is relative to the current working directory** (`Data Source=policyadmin.db`), so running the API from somewhere other than the repo root creates a separate DB.
- **Seed dates are hard-coded to 2025–2026** while validation uses `DateTime.UtcNow`, so date-dependent behaviour (claims inside policy period, cancellation before expiry) will change as real time passes.
- Claim numbers are generated as `CLM-{count + 900200}`, not from a sequence.
- Deliberately absent: authentication, per-user entitlements, idempotency keys on writes.

## Connecting clients

`.mcp.json` (Claude Code) and `.vscode/mcp.json` (VS Code Copilot) both register the server as `policy-admin` at `http://localhost:5090/mcp`; the servers must already be running. MCP Inspector: `npx @modelcontextprotocol/inspector`, transport "Streamable HTTP".

## demo-video/

A separate, self-contained artifact: an HTML animation (`index.html`) of captured real MCP traffic (`capture.json`/`capture.js`, produced by `capture.ps1`), rendered to MP4 by `recorder/` (Edge + ffmpeg) with a voiceover from `voiceover.ps1`. Capture against an isolated copy of the services on ports 5180/5190 so writes don't touch the normal DB. The dates in `capture.ps1` and the agent replies in `index.html` were written for 28 Nov 2026. Full steps are in `demo-video/README.md`.
