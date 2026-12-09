# Verify the key order of Start-NxWorker: -ApiKey, Worker__ApiKey (process, then .env), then the
# legacy shared key (process, then .env). Unrelated .env values are not imported.
$ErrorActionPreference = 'Stop'
if (-not $IsWindows -and $env:OS -ne 'Windows_NT') { Write-Output 'SKIP: NX launcher checks require Windows.'; return }

$originalLauncher = Join-Path (Split-Path $PSScriptRoot -Parent) 'scripts\Start-NxWorker.ps1'
$tempParent = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\')
$testRoot = Join-Path $tempParent ('Modelryx-nx-launcher-' + [guid]::NewGuid().ToString('N'))
$previousApiKey = [Environment]::GetEnvironmentVariable('Worker__ApiKey', 'Process')
$previousKey = [Environment]::GetEnvironmentVariable('MODELRYX_INTERNAL_WORKER_KEY', 'Process')
$previousCapture = [Environment]::GetEnvironmentVariable('MODELRYX_TEST_CAPTURE_PATH', 'Process')

function Invoke-LauncherCheck([string]$ExpectedKey, [string]$Label, [string]$ApiKey = '', [string]$RuntimeDirectory = '') {
    $capture = Join-Path $testRoot ($Label + '.txt')
    [Environment]::SetEnvironmentVariable('MODELRYX_TEST_CAPTURE_PATH', $capture, 'Process')
    $arguments = @(
        '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $launcher,
        '-Dotnet', $fakeDotnet, '-NxDirectory', $nx, '-DataDirectory', (Join-Path $testRoot ($Label + '-data'))
    )
    if ($ApiKey) { $arguments += @('-ApiKey', $ApiKey) }
    if ($RuntimeDirectory) {
        $arguments += @('-RuntimeDirectory', $RuntimeDirectory, '-EnableDevelopmentNativeProcessing',
            '-EnableDevelopmentAssemblyGlb', '-EnableDevelopmentDrawings', '-EnableDevelopmentDrawingPdf')
    }
    & powershell.exe @arguments
    if ($LASTEXITCODE) { throw "Launcher failed for $Label." }
    if (-not (Test-Path -LiteralPath $capture) -or (Get-Content -LiteralPath $capture -Raw).Trim() -cne $ExpectedKey) {
        throw "Launcher did not select the expected key for $Label."
    }
    if ($RuntimeDirectory) {
        $details = Get-Content -LiteralPath ($capture + '.options')
        if ($details[0] -ne (Join-Path $RuntimeDirectory 'adapter\Modelryx.NX.Adapter.exe') -or
            $details[1] -ne 'true' -or $details[2] -ne 'true' -or $details[3] -ne 'false') {
            throw 'Versioned runtime must use its own adapter and explicit drawing/PDF gates with production disabled.'
        }
    }
    Write-Output "PASS: $Label"
}

try {
    $launcher = Join-Path $testRoot 'nx_worker\scripts\Start-NxWorker.ps1'
    New-Item -ItemType Directory -Force -Path (Split-Path $launcher) | Out-Null
    Copy-Item -LiteralPath $originalLauncher -Destination $launcher
    Set-Content -LiteralPath (Join-Path $testRoot 'nx_worker\.env') -Encoding UTF8 -Value @(
        '# a comment and unrelated setting must be ignored by the launcher',
        'UNRELATED_SECRET=not-imported',
        'MODELRYX_INTERNAL_WORKER_KEY="from-root-env"'
    )
    $envFile = Join-Path $testRoot 'nx_worker\.env'
    $nx = Join-Path $testRoot 'NX'
    foreach ($relative in @('NXBIN\managed_core\NXOpen.dll', 'NXBIN\managed_core\NXOpen.UF.dll', 'NXBIN\libufun.dll')) {
        $path = Join-Path $nx $relative
        New-Item -ItemType Directory -Force -Path (Split-Path $path) | Out-Null
        Set-Content -LiteralPath $path -Value 'test marker'
    }
    $adapter = Join-Path $testRoot 'nx_worker\src\Modelryx.NX.Adapter\bin\Release\net8.0\Modelryx.NX.Adapter.exe'
    $api = Join-Path $testRoot 'nx_worker\src\Modelryx.NX.Api\bin\Release\net8.0\Modelryx.NX.Api.dll'
    foreach ($path in @($adapter, $api)) {
        New-Item -ItemType Directory -Force -Path (Split-Path $path) | Out-Null
        Set-Content -LiteralPath $path -Value 'test marker'
    }
    $fakeDotnet = Join-Path $testRoot 'fake-dotnet.cmd'
    Set-Content -LiteralPath $fakeDotnet -Encoding ASCII -Value @('@echo off',
        'echo %Worker__ApiKey%>"%MODELRYX_TEST_CAPTURE_PATH%"',
        '(echo %Worker__AdapterExecutable%&echo %Worker__DrawingProcessingEnabled%&echo %Worker__DrawingPdfEnabled%&echo %Worker__NativeProcessingQualified%)>"%MODELRYX_TEST_CAPTURE_PATH%.options"',
        'exit /b 0')

    [Environment]::SetEnvironmentVariable('Worker__ApiKey', $null, 'Process')
    [Environment]::SetEnvironmentVariable('MODELRYX_INTERNAL_WORKER_KEY', $null, 'Process')
    Invoke-LauncherCheck -ExpectedKey 'from-root-env' -Label 'root-env'
    [Environment]::SetEnvironmentVariable('MODELRYX_INTERNAL_WORKER_KEY', 'from-process-env', 'Process')
    Invoke-LauncherCheck -ExpectedKey 'from-process-env' -Label 'process-env'
    [Environment]::SetEnvironmentVariable('Worker__ApiKey', 'from-worker-env', 'Process')
    Invoke-LauncherCheck -ExpectedKey 'from-worker-env' -Label 'worker-env'
    Invoke-LauncherCheck -ExpectedKey 'from-argument' -Label 'argument' -ApiKey 'from-argument'
    [Environment]::SetEnvironmentVariable('Worker__ApiKey', $null, 'Process')
    Add-Content -LiteralPath $envFile -Encoding UTF8 -Value 'Worker__ApiKey=from-worker-dotenv'
    Invoke-LauncherCheck -ExpectedKey 'from-worker-dotenv' -Label 'worker-dotenv'
    Set-Content -LiteralPath $envFile -Encoding UTF8 -Value 'MODELRYX_INTERNAL_WORKER_KEY="from-root-env"'
    $runtime = Join-Path $testRoot 'versioned-runtime'
    foreach ($relative in @('adapter\Modelryx.NX.Adapter.exe', 'api\Modelryx.NX.Api.dll')) {
        $path = Join-Path $runtime $relative
        New-Item -ItemType Directory -Force -Path (Split-Path $path) | Out-Null
        Set-Content -LiteralPath $path -Value 'versioned test marker'
    }
    Invoke-LauncherCheck -ExpectedKey 'from-process-env' -Label 'versioned-drawings' -RuntimeDirectory $runtime
}
finally {
    [Environment]::SetEnvironmentVariable('Worker__ApiKey', $previousApiKey, 'Process')
    [Environment]::SetEnvironmentVariable('MODELRYX_INTERNAL_WORKER_KEY', $previousKey, 'Process')
    [Environment]::SetEnvironmentVariable('MODELRYX_TEST_CAPTURE_PATH', $previousCapture, 'Process')
    $resolved = [IO.Path]::GetFullPath($testRoot)
    if (-not $resolved.StartsWith($tempParent + '\', [StringComparison]::OrdinalIgnoreCase) -or
        [IO.Path]::GetFileName($resolved) -notlike 'Modelryx-nx-launcher-*') { throw 'Refusing cleanup outside the test-owned directory.' }
    if (Test-Path -LiteralPath $resolved) { Remove-Item -LiteralPath $resolved -Recurse -Force }
}

