$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$executable = Join-Path $root 'artifacts/mcp-server/mcp-server.exe'
if (-not (Test-Path -LiteralPath $executable)) { throw 'Run scripts/Build.ps1 first.' }
& $executable
if ($LASTEXITCODE -ne 0) { throw "MCP server exited with code $LASTEXITCODE" }
