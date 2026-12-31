[CmdletBinding()]
param(
    [string]$NxDirectory = 'C:\Program Files\Siemens\NX',
    [string]$Dotnet = '',
    [string]$ApiKey = '',
    [string]$StepWorkerApiKey = '',
    [string]$EnvironmentFile = '',
    [string]$StepWorkerUrl = '',
    [string]$ListenUrl = 'http://127.0.0.1:5094',
    [string]$DataDirectory = '',
    [string]$RuntimeDirectory = '',
    [string[]]$RequiredLicenseFeature = @(),
    [switch]$Build,
    [switch]$EnableDevelopmentNativeProcessing,
    [switch]$EnableDevelopmentAssemblyGlb,
    [switch]$EnableDevelopmentDrawings,
    [switch]$EnableDevelopmentDrawingPdf
)

# Runs the API in the current console so its child adapter can be stopped with Ctrl+C.
# This is deliberately not a production-qualification switch.
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent

function Get-DotEnvValue([string]$Path, [string]$Name) {
    if (-not (Test-Path -LiteralPath $Path)) { return $null }
    foreach ($line in Get-Content -LiteralPath $Path) {
        $text = $line.Trim()
        if (-not $text -or $text.StartsWith('#')) { continue }
        if ($text.StartsWith('export ')) { $text = $text.Substring(7).TrimStart() }
        if (-not $text.Contains('=')) { continue }
        $parts = $text -split '=', 2
        if ($parts[0].Trim() -cne $Name) { continue }
        $value = $parts[1].Trim()
        if ($value.Length -ge 2 -and (
            ($value.StartsWith('"') -and $value.EndsWith('"')) -or
            ($value.StartsWith("'") -and $value.EndsWith("'")))) {
            $value = $value.Substring(1, $value.Length - 2)
        }
        return $value
    }
    return $null
}

if ([string]::IsNullOrWhiteSpace($EnvironmentFile)) { $EnvironmentFile = Join-Path $repo '.env' }
else { $EnvironmentFile = [IO.Path]::GetFullPath($EnvironmentFile) }
# Dedicated keys first (process environment, then .env), then the legacy shared key.
$usedSharedKey = $false
if ([string]::IsNullOrWhiteSpace($ApiKey)) { $ApiKey = $env:Worker__ApiKey }
if ([string]::IsNullOrWhiteSpace($ApiKey)) { $ApiKey = Get-DotEnvValue $EnvironmentFile 'Worker__ApiKey' }
if ([string]::IsNullOrWhiteSpace($ApiKey)) { $ApiKey = $env:MODELRYX_INTERNAL_WORKER_KEY; $usedSharedKey = $true }
if ([string]::IsNullOrWhiteSpace($ApiKey)) {
    $ApiKey = Get-DotEnvValue $EnvironmentFile 'MODELRYX_INTERNAL_WORKER_KEY'
}
if ([string]::IsNullOrWhiteSpace($StepWorkerApiKey)) { $StepWorkerApiKey = $env:StepWorker__ApiKey }
if ([string]::IsNullOrWhiteSpace($StepWorkerApiKey)) { $StepWorkerApiKey = Get-DotEnvValue $EnvironmentFile 'StepWorker__ApiKey' }
if ([string]::IsNullOrWhiteSpace($StepWorkerUrl)) { $StepWorkerUrl = $env:StepWorker__ServiceUrl }
if ([string]::IsNullOrWhiteSpace($StepWorkerUrl)) { $StepWorkerUrl = Get-DotEnvValue $EnvironmentFile 'MODELRYX_STEP_WORKER_URL' }
$nx = [IO.Path]::GetFullPath($NxDirectory)
$managedCore = Join-Path $nx 'NXBIN\managed_core'
$nxBin = Join-Path $nx 'NXBIN'
if ([string]::IsNullOrWhiteSpace($Dotnet)) {
    $installedDotnet = Get-Command dotnet -ErrorAction SilentlyContinue
    $Dotnet = if ($installedDotnet) { $installedDotnet.Source } else { Join-Path $repo '.local\dotnet\dotnet.exe' }
}
if ([string]::IsNullOrWhiteSpace($DataDirectory)) { $DataDirectory = Join-Path $repo 'worker-data' }

foreach ($path in @(
    $Dotnet,
    (Join-Path $managedCore 'NXOpen.dll'),
    (Join-Path $managedCore 'NXOpen.UF.dll'),
    (Join-Path $nxBin 'libufun.dll')
)) {
    if (-not (Test-Path -LiteralPath $path)) { throw "Required NX worker file is missing: $path" }
}
if ([string]::IsNullOrWhiteSpace($ApiKey)) {
    throw 'ApiKey is required. Set Worker__ApiKey (or the legacy MODELRYX_INTERNAL_WORKER_KEY), or pass -ApiKey.'
}
if ($usedSharedKey) {
    Write-Warning 'Using the legacy shared MODELRYX_INTERNAL_WORKER_KEY. Set Worker__ApiKey to this worker''s key in the Modelryx server''s MODELRYX_CAD_WORKER_KEYS.'
}
if ([string]::IsNullOrWhiteSpace($StepWorkerApiKey) -and -not [string]::IsNullOrWhiteSpace($StepWorkerUrl)) {
    Write-Warning 'StepWorker__ApiKey is not set, so STEP conversion falls back to the shared or worker key. Give this host its own key in MODELRYX_STEP_WORKER_CLIENT_KEYS.'
}
if ($ListenUrl -notmatch '^https?://') { throw 'ListenUrl must begin with http:// or https://.' }
if ($EnableDevelopmentAssemblyGlb -and !$EnableDevelopmentNativeProcessing) {
    throw 'EnableDevelopmentAssemblyGlb also requires EnableDevelopmentNativeProcessing.'
}
if ($EnableDevelopmentDrawings -and !$EnableDevelopmentNativeProcessing) {
    throw 'EnableDevelopmentDrawings also requires EnableDevelopmentNativeProcessing.'
}
if ($EnableDevelopmentDrawingPdf -and !$EnableDevelopmentDrawings) {
    throw 'EnableDevelopmentDrawingPdf also requires EnableDevelopmentDrawings.'
}

$adapterProject = Join-Path $repo 'src\Modelryx.NX.Adapter\Modelryx.NX.Adapter.csproj'
$apiProject = Join-Path $repo 'src\Modelryx.NX.Api\Modelryx.NX.Api.csproj'
$adapter = Join-Path $repo 'src\Modelryx.NX.Adapter\bin\Release\net8.0\Modelryx.NX.Adapter.exe'
$api = Join-Path $repo 'src\Modelryx.NX.Api\bin\Release\net8.0\Modelryx.NX.Api.dll'
if ($RuntimeDirectory) {
    $RuntimeDirectory = [IO.Path]::GetFullPath($RuntimeDirectory)
    $adapter = Join-Path $RuntimeDirectory 'adapter\Modelryx.NX.Adapter.exe'
    $api = Join-Path $RuntimeDirectory 'api\Modelryx.NX.Api.dll'
}
if ($Build) {
    $adapterArguments = @('build', $adapterProject, '--configuration', 'Release', "-p:NxOpenDirectory=$managedCore")
    $apiArguments = @('build', $apiProject, '--configuration', 'Release')
    if ($RuntimeDirectory) {
        $adapterArguments += @('--output', (Split-Path $adapter -Parent))
        $apiArguments += @('--output', (Split-Path $api -Parent))
    }
    & $Dotnet @adapterArguments
    if ($LASTEXITCODE) { throw "NX adapter build failed with exit code $LASTEXITCODE." }
    & $Dotnet @apiArguments
    if ($LASTEXITCODE) { throw "NX API build failed with exit code $LASTEXITCODE." }
}
foreach ($path in @($adapter, $api)) {
    if (-not (Test-Path -LiteralPath $path)) {
        throw "Worker binary is missing: $path. Run with -Build on this NX host."
    }
}

New-Item -ItemType Directory -Path $DataDirectory -Force | Out-Null
$previous = @{}
foreach ($name in @(
    'MODELRYX_NXOPEN_DIR', 'MODELRYX_NX_NATIVE_ENABLED', 'UGII_BASE_DIR', 'PATH',
    'ASPNETCORE_URLS', 'Worker__ApiKey', 'Worker__DataDirectory', 'Worker__AdapterExecutable',
    'Worker__ProcessingEnabled', 'Worker__AllowUnqualifiedAdapter',
    'Worker__NativeProcessingQualified', 'Worker__NativeGlbQualified', 'Worker__NativeLicenseFeatures', 'Worker__AssemblyGlbEnabled'
    'StepWorker__ServiceUrl', 'StepWorker__ApiKey', 'Worker__DrawingProcessingEnabled', 'Worker__DrawingPdfEnabled'
)) { $previous[$name] = [Environment]::GetEnvironmentVariable($name, 'Process') }

try {
    $env:MODELRYX_NXOPEN_DIR = $managedCore
    $env:UGII_BASE_DIR = $nx
    if (-not (($env:PATH -split ';') | Where-Object { $_ -and [IO.Path]::GetFullPath($_).Equals($nxBin, [StringComparison]::OrdinalIgnoreCase) })) {
        $env:PATH = "$nxBin;$env:PATH"
    }
    $env:ASPNETCORE_URLS = $ListenUrl
    $env:Worker__ApiKey = $ApiKey
    if (-not [string]::IsNullOrWhiteSpace($StepWorkerUrl)) { $env:StepWorker__ServiceUrl = $StepWorkerUrl }
    if (-not [string]::IsNullOrWhiteSpace($StepWorkerApiKey)) { $env:StepWorker__ApiKey = $StepWorkerApiKey }
    $env:Worker__DataDirectory = [IO.Path]::GetFullPath($DataDirectory)
    $env:Worker__AdapterExecutable = $adapter
    $env:Worker__NativeProcessingQualified = 'false'
    $env:Worker__NativeGlbQualified = 'false'
    $env:Worker__AssemblyGlbEnabled = if ($EnableDevelopmentAssemblyGlb) { 'true' } else { 'false' }
    $env:Worker__DrawingProcessingEnabled = if ($EnableDevelopmentDrawings) { 'true' } else { 'false' }
    $env:Worker__DrawingPdfEnabled = if ($EnableDevelopmentDrawingPdf) { 'true' } else { 'false' }
    $env:Worker__NativeLicenseFeatures = $RequiredLicenseFeature -join ';'
    $env:MODELRYX_NX_NATIVE_ENABLED = if ($EnableDevelopmentNativeProcessing) { 'true' } else { 'false' }
    $env:Worker__ProcessingEnabled = if ($EnableDevelopmentNativeProcessing) { 'true' } else { 'false' }
    $env:Worker__AllowUnqualifiedAdapter = if ($EnableDevelopmentNativeProcessing) { 'true' } else { 'false' }

    if ($EnableDevelopmentNativeProcessing) {
        Write-Warning 'Starting development-only NX native processing. Production qualification and routing remain disabled.'
    } else {
        Write-Host 'Starting diagnostic-only NX worker. Use -EnableDevelopmentNativeProcessing for explicit development extraction.'
    }
    & $Dotnet $api
    if ($LASTEXITCODE) { throw "NX API exited with code $LASTEXITCODE." }
}
finally {
    foreach ($name in $previous.Keys) { [Environment]::SetEnvironmentVariable($name, $previous[$name], 'Process') }
}

