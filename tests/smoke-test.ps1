<#
  Speaks raw MCP (JSON-RPC 2.0 over Streamable HTTP) to the local MCP server, doing what an
  agent does: initialize, list tools, call tools. Start the API and MCP server first.

    pwsh tests/smoke-test.ps1                 # read + FileClaim + an expected error
    pwsh tests/smoke-test.ps1 -IncludeCancel  # also cancels MOT-200990 (delete policyadmin.db to reset)
#>
param(
    [string]$McpUrl = 'http://localhost:5090/mcp',
    [switch]$IncludeCancel
)
$ErrorActionPreference = 'Stop'
$script:id = 0

function Invoke-Mcp([string]$Method, [hashtable]$Params = @{}) {
    $script:id++
    $body = @{ jsonrpc = '2.0'; id = $script:id; method = $Method; params = $Params } | ConvertTo-Json -Depth 10
    $resp = Invoke-WebRequest -Uri $McpUrl -Method Post -Body $body -ContentType 'application/json' `
        -Headers @{ Accept = 'application/json, text/event-stream' }
    # Response may be plain JSON or an SSE stream ("data: {...}" lines).
    $text = $resp.Content
    $json = if ($text.TrimStart().StartsWith('{')) { $text } else {
        ($text -split "`n" | Where-Object { $_ -like 'data:*' } | Select-Object -Last 1).Substring(5)
    }
    $msg = $json | ConvertFrom-Json
    if ($msg.error) { throw "JSON-RPC error: $($msg.error.message)" }
    $msg.result
}

function Invoke-Tool([string]$Name, [hashtable]$Arguments) {
    Write-Host "`n>>> tools/call $Name $($Arguments | ConvertTo-Json -Compress)" -ForegroundColor Cyan
    $r = Invoke-Mcp 'tools/call' @{ name = $Name; arguments = $Arguments }
    $color = if ($r.isError) { 'Yellow' } else { 'Gray' }
    if ($r.isError) { Write-Host '    (isError = true: the model sees this and can react)' -ForegroundColor Yellow }
    $r.content | ForEach-Object { Write-Host "    $($_.text)" -ForegroundColor $color }
}

Write-Host '>>> initialize' -ForegroundColor Cyan
$init = Invoke-Mcp 'initialize' @{
    protocolVersion = '2025-06-18'; capabilities = @{}
    clientInfo = @{ name = 'smoke-test'; version = '1.0' }
}
"    server: $($init.serverInfo.name) $($init.serverInfo.version), protocol $($init.protocolVersion)"
"    instructions: $($init.instructions)"

Write-Host "`n>>> tools/list" -ForegroundColor Cyan
(Invoke-Mcp 'tools/list').tools | ForEach-Object {
    $a = $_.annotations
    $flags = @(if ($a.readOnlyHint) { 'read-only' }; if ($a.destructiveHint) { 'DESTRUCTIVE' }) -join ', '
    "    {0,-15} [{1}] params: {2}" -f $_.name, $flags, (($_.inputSchema.properties.PSObject.Properties.Name) -join ', ')
}

$today = Get-Date
Invoke-Tool 'SearchPolicies' @{ holderName = 'hart' }
Invoke-Tool 'GetPolicy'      @{ policyNumber = 'COM-300045' }
Invoke-Tool 'FileClaim'      @{ policyNumber = 'HOM-100234'; lossDate = $today.AddDays(-3).ToString('yyyy-MM-dd')
                                description = 'Storm blew tiles off the roof, water coming into loft'; estimatedAmount = 1850 }
Invoke-Tool 'FileClaim'      @{ policyNumber = 'HOM-100512'; lossDate = $today.AddDays(-1).ToString('yyyy-MM-dd')
                                description = 'Burst pipe in kitchen'; estimatedAmount = 900 }   # expected: Lapsed policy error
if ($IncludeCancel) {
    Invoke-Tool 'CancelPolicy' @{ policyNumber = 'MOT-200990'; effectiveDate = $today.AddDays(3).ToString('yyyy-MM-dd'); reason = 'Vehicle sold' }
}
