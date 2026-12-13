<#
  Captures real MCP traffic for the demo video's scenarios and saves it to capture.json.
  Run it against an isolated PoC instance (fresh database), not the one you are using:
    API on :5180 with its own DB file, MCP server on :5190 pointing at it.
#>
param([string]$McpUrl = 'http://localhost:5190/mcp', [string]$Out = "$PSScriptRoot\capture.json")
$ErrorActionPreference = 'Stop'
$script:id = 0

function Invoke-Mcp([string]$Method, [hashtable]$Params = @{}) {
    $script:id++
    $req = [ordered]@{ jsonrpc = '2.0'; id = $script:id; method = $Method; params = $Params }
    $resp = Invoke-WebRequest -Uri $McpUrl -Method Post -Body ($req | ConvertTo-Json -Depth 10) `
        -ContentType 'application/json' -Headers @{ Accept = 'application/json, text/event-stream' }
    $text = $resp.Content
    $json = if ($text.TrimStart().StartsWith('{')) { $text } else {
        ($text -split "`n" | Where-Object { $_ -like 'data:*' } | Select-Object -Last 1).Substring(5) }
    [ordered]@{ request = $req; response = ($json | ConvertFrom-Json) }
}

function Call([string]$Name, [hashtable]$Arguments) {
    $x = Invoke-Mcp 'tools/call' @{ name = $Name; arguments = $Arguments }
    [ordered]@{ tool = $Name; arguments = $Arguments; isError = [bool]$x.response.result.isError
                text = $x.response.result.content[0].text }
}

$capture = [ordered]@{}
$capture.initialize = (Invoke-Mcp 'initialize' @{ protocolVersion = '2025-06-18'; capabilities = @{}
                                                  clientInfo = @{ name = 'demo-capture'; version = '1.0' } }).response.result
$capture.tools = (Invoke-Mcp 'tools/list').response.result.tools
$capture.scenarios = @(
    [ordered]@{ id = 'q1'; calls = @( (Call 'SearchPolicies' @{ holderName = 'Amelia Hart' }) ) }
    [ordered]@{ id = 'q2'; calls = @( (Call 'SearchPolicies' @{ holderName = 'Northgate' }),
                                      (Call 'GetPolicy' @{ policyNumber = 'COM-300045' }) ) }
    [ordered]@{ id = 'q3'; calls = @( (Call 'SearchPolicies' @{ holderName = 'Rahul Mehta'; product = 'Home' }),
                                      (Call 'FileClaim' @{ policyNumber = 'HOM-100512'; lossDate = '2026-11-27'
                                                           description = 'Burst pipe in the kitchen'; estimatedAmount = 900 }) ) }
    [ordered]@{ id = 'q4'; calls = @( (Call 'SearchPolicies' @{ holderName = 'Amelia Hart'; product = 'Home' }),
                                      (Call 'FileClaim' @{ policyNumber = 'HOM-100234'; lossDate = '2026-11-24'
                                                           description = 'Storm damage to the roof'; estimatedAmount = 1850 }) ) }
    [ordered]@{ id = 'q5'; calls = @( (Call 'SearchPolicies' @{ holderName = "Siobhan O'Neill"; product = 'Motor' }),
                                      (Call 'CancelPolicy' @{ policyNumber = 'MOT-200990'; effectiveDate = '2026-11-30'
                                                              reason = 'Vehicle sold' }) ) }
)
$capture | ConvertTo-Json -Depth 20 | Set-Content $Out -Encoding utf8
"Saved $Out"
$capture.scenarios | ForEach-Object { $_.calls } | ForEach-Object {
    "{0,-15} err={1,-5} {2}" -f $_.tool, $_.isError, $_.text.Substring(0, [Math]::Min(150, $_.text.Length)) }
