# Uses a Flutter installation on PATH or the verified SDK prepared in this workspace.
param([Parameter(ValueFromRemainingArguments = $true)][string[]]$FlutterArgs)
$ErrorActionPreference = 'Stop'
$appRoot = Split-Path -Parent $PSScriptRoot
$workspaceRoot = Split-Path -Parent $appRoot
$flutterCommand = Get-Command flutter -ErrorAction SilentlyContinue
$flutterExecutable = if ($flutterCommand) { $flutterCommand.Source } else {
    Join-Path $workspaceRoot 'work/flutter-toolchain/full/flutter/bin/flutter.bat'
}
if (-not (Test-Path -LiteralPath $flutterExecutable)) {
    throw 'Instala Flutter estable y agrega su carpeta bin al PATH. Consulta README.md.'
}
if (-not $FlutterArgs) { $FlutterArgs = @('doctor') }
$previousPubCache = $env:PUB_CACHE
$previousAppData = $env:APPDATA
$previousAnalytics = $env:FLUTTER_SUPPRESS_ANALYTICS
Push-Location -LiteralPath $appRoot
try {
    $env:PUB_CACHE = Join-Path $workspaceRoot 'work/pub-cache'
    $env:APPDATA = Join-Path $workspaceRoot 'work/dart-config'
    $env:FLUTTER_SUPPRESS_ANALYTICS = 'true'
    & $flutterExecutable @FlutterArgs
    if ($LASTEXITCODE -ne 0) { throw "Flutter finalizó con código $LASTEXITCODE." }
} finally {
    Pop-Location
    $env:PUB_CACHE = $previousPubCache
    $env:APPDATA = $previousAppData
    $env:FLUTTER_SUPPRESS_ANALYTICS = $previousAnalytics
}
