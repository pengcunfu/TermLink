# Start the Vite dev server for webui, then launch the WPF host pointed at it.
# Usage: powershell -File scripts/run-dev.ps1 [-Port 15173]
param(
    [int]$Port = 15173
)

$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$webui = Join-Path $root 'webui'
$csproj = Join-Path $root 'TermLink\TermLink.csproj'

if (-not (Test-Path (Join-Path $webui 'node_modules'))) {
    Push-Location $webui
    try {
        & npm install --no-audit --no-fund
        if ($LASTEXITCODE -ne 0) { throw 'npm install failed' }
    } finally {
        Pop-Location
    }
}

$outLog = Join-Path $webui '.vite-dev.out.log'
$errLog = Join-Path $webui '.vite-dev.err.log'
Remove-Item $outLog, $errLog -ErrorAction SilentlyContinue

$vite = Start-Process -FilePath 'cmd.exe' `
    -ArgumentList '/c', "npm run dev -- --host 127.0.0.1 --port $Port --strictPort" `
    -WorkingDirectory $webui -NoNewWindow -PassThru `
    -RedirectStandardOutput $outLog -RedirectStandardError $errLog

function Test-Port([int]$p) {
    $client = New-Object System.Net.Sockets.TcpClient
    try {
        $ar = $client.BeginConnect('127.0.0.1', $p, $null, $null)
        if ($ar.AsyncWaitHandle.WaitOne(300)) {
            $client.EndConnect($ar)
            return $true
        }
        return $false
    } catch {
        return $false
    } finally {
        $client.Close()
    }
}

try {
    $deadline = (Get-Date).AddSeconds(60)
    while (-not (Test-Port $Port)) {
        if ($vite.HasExited) {
            Write-Host '[error] vite dev server exited early'
            if (Test-Path $outLog) { Get-Content $outLog }
            if (Test-Path $errLog) { Get-Content $errLog }
            exit 1
        }
        if ((Get-Date) -gt $deadline) {
            Write-Host "[error] timed out waiting for vite on port $Port"
            exit 1
        }
        Start-Sleep -Milliseconds 200
    }

    $env:TERMLINK_WEBUI_URL = "http://127.0.0.1:$Port"
    Write-Host "[dev] webui dev server -> $env:TERMLINK_WEBUI_URL"

    Push-Location $root
    try {
        & dotnet run --project $csproj -c Debug
        $code = $LASTEXITCODE
    } finally {
        Pop-Location
    }
} finally {
    if ($vite -and -not $vite.HasExited) {
        & taskkill.exe /PID $vite.Id /T /F 2>$null | Out-Null
    }
    Remove-Item $outLog, $errLog -ErrorAction SilentlyContinue
}

exit $code
