$ErrorActionPreference = 'Stop'
foreach ($port in @(26767, 26768)) {
    try {
        $health = Invoke-RestMethod -Uri "http://127.0.0.1:$port/healthz" -TimeoutSec 2 -NoProxy
        if ($health.service -eq 'AmongLLM' -and $health.protocolVersion -eq 1 -and $health.serverId -and $health.port -eq $port) {
            return "http://127.0.0.1:$port/mcp"
        }
    } catch { }
}
throw 'No AmongLLM service was found on ports 26767 or 26768. Start the server first.'
