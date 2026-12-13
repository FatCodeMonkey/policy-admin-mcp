using PolicyAdmin.TestUi.Components;
using PolicyAdmin.TestUi.Services;

// Test UI for the policy-admin MCP server, with two agents to choose from:
//  - Claude Code: each message runs `claude -p` headless with only that MCP server attached, using the local sign-in.
//  - Local (Ollama): the PolicyAdmin.AgentCore agent runs in this process against a local model.
// Local, single-user use only.

var builder = WebApplication.CreateBuilder(args);

// There's no launchSettings.json, so `dotnet run` starts in the Production environment, where framework
// files such as _framework/blazor.web.js aren't served from the build output. This turns that on anyway.
builder.WebHost.UseStaticWebAssets();

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

builder.Services.Configure<ClaudeCliOptions>(builder.Configuration.GetSection("ClaudeCli"));
builder.Services.AddSingleton<ClaudeCliRunner>();
builder.Services.AddHttpClient("probe", c => c.Timeout = TimeSpan.FromSeconds(3));
builder.Services.AddSingleton<McpProbe>();
builder.Services.Configure<LocalAgentOptions>(builder.Configuration.GetSection("LocalAgent"));
builder.Services.AddSingleton<LocalAgentRunner>();

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseAntiforgery();

app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();
