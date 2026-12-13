# Policy Admin MCP PoC

> **A learning aid, not production software.** All people, policies and claims are fictional.
> There's no authentication, so run it on your own machine only.
> See [what's left out](#not-included-deliberately-for-a-local-poc).

A local proof of concept: a small insurance **policy admin REST API** with read and write
operations, plus an **MCP server** that exposes those operations as tools for AI agents.
All data is fictional.

```
 MCP client (VS Code Copilot, Claude Code, MCP Inspector, tests/smoke-test.ps1)
        │  MCP over Streamable HTTP
        ▼
 PolicyAdmin.Mcp   http://localhost:5090/mcp    ← stands in for APIM's AI Gateway MCP endpoint
        │  plain HTTP/JSON
        ▼
 PolicyAdmin.Api   http://localhost:5080        ← ordinary REST API, knows nothing about MCP
        │  EF Core
        ▼
 SQLite  policyadmin.db (created and seeded on first run)
```

## Follow along

This repo grows one small feature at a time. Each one answers a question about building AI agents,
and each finished one has a git tag, so you can check out the code as it was then:

```powershell
git checkout ep-01-what-is-mcp
```

[ROADMAP.md](ROADMAP.md) lists what's done and what's planned.

## Operations and tools

| API operation (operationId) | HTTP | MCP tool | Hints |
|---|---|---|---|
| SearchPolicies | `GET /policies?holderName=&status=&product=` | SearchPolicies | read-only |
| GetPolicy | `GET /policies/{policyNumber}` | GetPolicy | read-only |
| FileClaim | `POST /policies/{policyNumber}/claims` | FileClaim | write |
| CancelPolicy | `POST /policies/{policyNumber}/cancel` | CancelPolicy | write, **destructive** |

Seed data: 4 policyholders, 6 policies (Home, Motor, Travel, Commercial Property, one Lapsed)
and 2 claims. Try *"What policies does Amelia Hart have?"* or *"Northgate Bakery has had a
break-in, can you log a claim?"*

## Run it

Needs the .NET 10 SDK. In two terminals:

```powershell
dotnet run --project src/PolicyAdmin.Api
```
```powershell
dotnet run --project src/PolicyAdmin.Mcp
```

Smoke test (speaks raw MCP JSON-RPC: initialize, tools/list, tools/call):

```powershell
pwsh tests/smoke-test.ps1
```

Reset the data: stop the API and delete `src/PolicyAdmin.Api/policyadmin.db*`.

## Test UI (chat in the browser)

`src/PolicyAdmin.TestUi` is a Blazor app for trying the MCP server in plain English without the
terminal. It has two agents, chosen with the **Agent** control under the message box. The page
shows every tool call either agent makes: arguments, result, errors and refusals.

- **Claude Code**: each message runs Claude Code headless (`claude -p`) with only the `policy-admin`
  MCP server attached. It uses your Claude Code sign-in, so you need Claude Code installed and signed in
  (`claude auth login`). There's no API key and no extra billing. The cost shown under each answer is
  what that answer would cost on an API key.
- **Local (Ollama)**: the same agent as `PolicyAdmin.Agent` (below), running inside the web app on
  any Ollama model you have pulled. Nothing leaves the machine. Token counts are shown instead of a cost.

With the API and MCP server running (and Ollama, for the local agent), in a third terminal:

```powershell
dotnet run --project src/PolicyAdmin.TestUi    # http://localhost:5100
```

- The header shows whether the chosen agent (Claude Code or Ollama), the MCP server and the API are
  each reachable. Click any tool call in the trace to open it in the inspector, which shows the
  arguments, the result or error, and the tool description the model read. The **Tools** tab shows
  exactly what `tools/list` returns.
- **Write tools** is off by default. While it's off, the agent can only call the read-only tools
  (`SearchPolicies`, `GetPolicy`). A `FileClaim` or `CancelPolicy` call is refused, and the agent is
  told it was refused. Turn it on to let writes through:
  - **Local agent:** each write call pauses with **Approve** and **Decline** buttons, like the console
    agent's `y`/`n` prompt.
  - **Claude Code:** writes run without asking you, because headless Claude Code has no way to ask.
    They change the database.
- **The agent and the local model** are fixed for a chat once the first message is sent; **New chat**
  starts over. For Claude Code, **model and effort** can be changed between messages.
- **The system prompt** is fixed for a chat once the first message is sent.
  - **Claude Code:** clear it to use Claude Code's own default prompt.
  - **Local agent:** the panel starts with the same instructions as `PolicyAdmin.Agent`. Today's date,
    the calendar and the server's instructions are always added after them.
- The Claude Code CLI runs in `%TEMP%\PolicyAdmin.TestUi`, so it doesn't load this repo's `CLAUDE.md`
  or `.mcp.json`. Built-in tools, user settings, hooks and other MCP servers are all switched off.
  Settings are in the `ClaudeCli` and `LocalAgent` sections of `src/PolicyAdmin.TestUi/appsettings.json`.
- Local, single-user use only. It drives your personal Claude Code sign-in.

## Local agent (Ollama, nothing leaves the machine)

`src/PolicyAdmin.Agent` is a home-made AI agent: a console chat app that runs a local Ollama model
against the MCP server, built on `Microsoft.Extensions.AI`, the MCP C# SDK client and OllamaSharp.
No cloud APIs are called. The agent itself is in `src/PolicyAdmin.AgentCore` and is shared with the
Test UI. `src/PolicyAdmin.Agent/Program.cs` is the console front end.

With Ollama running, the API and the MCP server started, and the model pulled
(`ollama pull gpt-oss:20b`), in a third terminal:

```powershell
dotnet run --project src/PolicyAdmin.Agent
```

- **Choose a model** with `-- --model mistral-small3.2:24b`. The model must support tool calling.
  Defaults are in `src/PolicyAdmin.Agent/appsettings.json`: Ollama URL, model, and a context size
  (`NumCtx`) of 16k.
- **Every tool call is shown** with its arguments and a short version of its result, so you can
  see what the model decided.
- **The code enforces approval.** `ApprovalGate` (in AgentCore) reads each tool's MCP annotations. Read-only
  tools run straight away. Write and destructive tools wait for you to type `y`, whatever the
  model decides. If you decline, the model is told and asked not to retry.
- **The system prompt** is `PolicyAgent.DefaultInstructions` plus `BuildSystemPrompt` in AgentCore. It includes a calendar for the past and coming week,
  because small models are poor at working out what "on Tuesday" means.
- **Tested with `gpt-oss:20b` on 29 Nov 2026.** All five demo questions worked, as did the 409
  error path and declining a cancellation. Answers took about 10–25 s on an RTX 3060 Ti.
  Before the calendar was added, the model got "Tuesday" wrong. Unlike Claude, it sometimes
  offers things no tool can do, such as "reactivate the policy".

## Connect an agent

- **VS Code (GitHub Copilot agent mode):** open this folder. `.vscode/mcp.json` already points
  at the server. Start it from the MCP view, then ask questions in agent mode.
- **Claude Code (desktop app or CLI):** `.mcp.json` registers the server for this folder.
  Start a new session in the folder, with the servers already running, and approve the
  `policy-admin` server when asked. With the CLI you can also add it by hand:
  `claude mcp add --transport http policy-admin http://localhost:5090/mcp`
  (install the CLI first with `irm https://claude.ai/install.ps1 | iex`).
- **MCP Inspector** (a UI for poking at tools by hand): `npx @modelcontextprotocol/inspector`,
  then connect to `http://localhost:5090/mcp` with transport "Streamable HTTP".

## Where the "prompting" lives

- **Tool descriptions:** the `[Description]` attributes in `src/PolicyAdmin.Mcp/PolicyTools.cs`,
  mirrored in the API's OpenAPI summaries and descriptions. These are what the model reads.
- **Server instructions:** `ServerInstructions` in `src/PolicyAdmin.Mcp/Program.cs`, optional
  guidance sent to clients at `initialize`.
- **Agent system prompt:** belongs to whichever agent you connect. For the local agent, it's
  `PolicyAgent.DefaultInstructions` in `src/PolicyAdmin.AgentCore/PolicyAgent.cs`.

## Moving to APIM later

1. Host the API somewhere APIM can reach it, then import it into APIM from
   `http://<host>/openapi/v1.json`. The operationIds, summaries and parameter descriptions
   come across as-is.
2. In APIM: **MCP Servers → Create → Expose an API as an MCP server**, then pick the four
   operations (or only the read ones to begin with).
3. Point the same MCP clients at the APIM MCP endpoint instead of `localhost:5090`, and add
   policies (JWT validation, rate limits, logging).

At that point `PolicyAdmin.Mcp` is no longer needed, because APIM does its job. Keeping it
lets you compare the hand-written and gateway-generated tool definitions side by side.

## Not included (deliberately, for a local PoC)

No authentication, no per-user entitlements, and no idempotency keys on writes. Those are the
first things to design before anything real, and APIM policies cover much of the first two.

## Licence

[MIT](LICENSE)
