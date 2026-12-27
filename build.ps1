param(
    [string]$DotnetPath = "dotnet"
)

$ErrorActionPreference = "Stop"

$serverProj = Join-Path $PSScriptRoot "Server\QuickCashExchangeServer.csproj"
$clientProj = Join-Path $PSScriptRoot "Client\QuickCashExchangeClient.csproj"

Write-Host "Building QuickSell Server (Release)..."
& $DotnetPath build $serverProj -c Release
if ($LASTEXITCODE -ne 0) {
    Write-Error "Server build failed with exit code $LASTEXITCODE"
    exit $LASTEXITCODE
}

Write-Host "Building QuickSell Client (Release)..."
& $DotnetPath build $clientProj -c Release
if ($LASTEXITCODE -ne 0) {
    Write-Error "Client build failed with exit code $LASTEXITCODE"
    exit $LASTEXITCODE
}

$serverOut = Join-Path $PSScriptRoot "Server\bin\Release\net10.0\QuickCashExchangeServer.dll"
$clientOut = Join-Path $PSScriptRoot "Client\bin\Release\net10.0\QuickCashExchangeClient.dll"
Write-Host "Build succeeded:"
Write-Host "  Server: $serverOut"
Write-Host "  Client: $clientOut"
