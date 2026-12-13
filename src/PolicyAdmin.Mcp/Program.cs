using PolicyAdmin.Mcp;

// MCP server for the Policy Admin API, over Streamable HTTP at http://localhost:5090/mcp.
// This stands in for the endpoint APIM's AI Gateway would host for you.

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddHttpClient("PolicyApi", c =>
    c.BaseAddress = new Uri(builder.Configuration["PolicyApi:BaseUrl"] ?? "http://localhost:5080"));

builder.Services
    .AddMcpServer(o =>
    {
        o.ServerInfo = new() { Name = "policy-admin", Version = "1.0.0" };
        // Server-level guidance that MCP clients may pass to the model alongside the tool list.
        o.ServerInstructions =
            "Tools for a fictional insurance policy administration system. " +
            "If the user gives a customer name rather than a policy number, call SearchPolicies first. " +
            "Always confirm details with the user before calling FileClaim or CancelPolicy.";
    })
    .WithHttpTransport(o => o.Stateless = true) // no session affinity needed, like a gateway-fronted server
    .WithTools<PolicyTools>();

var app = builder.Build();

app.MapMcp("/mcp");
app.MapGet("/", () => "Policy Admin MCP server. MCP endpoint: /mcp");

app.Run();
