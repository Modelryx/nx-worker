param(
    [string]$NxDirectory = 'C:/Program Files/Siemens/NX2506',
    [string]$BuildConfiguration = 'Parity',
    [switch]$SkipSavedViewQualification
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$run = Join-Path $repo ('artifacts/parity-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $run | Out-Null
$adapter = Join-Path $repo "src/Modelryx.NX.Adapter/bin/$BuildConfiguration/net8.0/Modelryx.NX.Adapter.exe"
$preprocessor = Join-Path $repo 'src/Modelryx.NX.Preprocessor/bin/Release/net8.0/Modelryx.NX.Preprocessor.exe'
function Run-Native([string]$executable, [string[]]$arguments, [string]$label, [hashtable]$extra = @{}) {
    $diagnostics = Join-Path $run ($label + '-diagnostics')
    New-Item -ItemType Directory -Path $diagnostics | Out-Null
    $start = [Diagnostics.ProcessStartInfo]::new($executable)
    $start.UseShellExecute = $false; $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true; $start.RedirectStandardError = $true
    foreach ($argument in $arguments) { $start.ArgumentList.Add($argument) }
    $start.Environment['UGII_BASE_DIR'] = $NxDirectory
    $start.Environment['PATH'] = (Join-Path $NxDirectory 'NXBIN') + ';' + $env:PATH
    $start.Environment['MODELRYX_NXOPEN_DIR'] = Join-Path $NxDirectory 'NXBIN/managed_core'
    $start.Environment['MODELRYX_NX_NATIVE_ENABLED'] = 'true'
    foreach ($name in @('TEMP','TMP','UGII_TMP_DIR')) { $start.Environment[$name] = $diagnostics }
    foreach ($entry in $extra.GetEnumerator()) { $start.Environment[$entry.Key] = [string]$entry.Value }
    $process = [Diagnostics.Process]::Start($start)
    $stdout = $process.StandardOutput.ReadToEndAsync(); $stderr = $process.StandardError.ReadToEndAsync()
    try {
        if (!$process.WaitForExit(180000)) { $process.Kill($true); throw "$label timed out" }
        [IO.File]::WriteAllText((Join-Path $run "$label.stdout.log"), $stdout.GetAwaiter().GetResult())
        [IO.File]::WriteAllText((Join-Path $run "$label.stderr.log"), $stderr.GetAwaiter().GetResult())
        if ($process.ExitCode -ne 0) { throw "$label failed; see $run" }
    } finally { if (!$process.HasExited) { $process.Kill($true) }; $process.Dispose() }
}
$fixtures = Join-Path $run 'fixtures'
Run-Native (Join-Path $NxDirectory 'NXBIN/run_journal.exe') @((Join-Path $PSScriptRoot 'create_native_reference_fixture.py')) 'fixtures' @{
    MODELRYX_NX_REFERENCE_FIXTURE_DIRECTORY = $fixtures
}
Run-Native $adapter @('--license-probe',(Join-Path $run 'license.json')) 'license'
$sources = Get-ChildItem $fixtures -Filter '*.prt'
$hashes = @{}; foreach ($source in $sources) { $hashes[$source.FullName] = (Get-FileHash -LiteralPath $source.FullName).Hash }
foreach ($name in @('reference-metric','reference-inch')) {
    $workspace = Join-Path $run $name; New-Item -ItemType Directory -Path $workspace | Out-Null
    Copy-Item -LiteralPath (Join-Path $fixtures "$name.prt") -Destination $workspace
    $request = @{ contractVersion='1.0'; jobId=[guid]::NewGuid().ToString(); workspacePath=$workspace;
        rootPath="$name.prt"; snapshotPath='adapter/nx.snapshot.json'; outputDirectory='adapter/output';
        resultPath='adapter/result.json'; requestedOutputs=@('native-snapshot','glb'); readOnly=$true }
    $requestPath = Join-Path $workspace 'request.json'; $request | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $requestPath
    Run-Native $adapter @('--request',$requestPath) $name @{ MODELRYX_NX_REFERENCE_GEOMETRY_ENABLED='true' }
    $result = Get-Content (Join-Path $workspace 'adapter/result.json') -Raw | ConvertFrom-Json
    if (!($result.outputs | Where-Object role -eq 'glb')) { throw "Reference GLB missing: $($result.warnings -join ' ')" }
}
$workspace = Join-Path $run 'representations'; New-Item -ItemType Directory -Path $workspace | Out-Null
foreach ($source in $sources) { Copy-Item -LiteralPath $source.FullName -Destination $workspace }
$request = @{ contractVersion='1.0'; jobId=[guid]::NewGuid().ToString(); workspacePath=$workspace;
    rootPath='reference-metric.prt'; snapshotPath='adapter/nx.snapshot.json'; outputDirectory='adapter/output';
    resultPath='adapter/result.json'; requestedOutputs=@('native-snapshot','drawing-representations','presentation-representations'); readOnly=$true }
if ($SkipSavedViewQualification) { $request.requestedOutputs = @('native-snapshot','drawing-representations') }
$requestPath = Join-Path $workspace 'request.json'; $request | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $requestPath
Run-Native $adapter @('--request',$requestPath) 'representations' @{
    MODELRYX_NX_RELATED_DRAWINGS_ENABLED='true'; MODELRYX_NX_DRAWING_ENABLED='true';
    MODELRYX_NX_DRAWING_PDF_ENABLED='true'; MODELRYX_NX_SAVED_VIEWS_ENABLED='true'
}
$result = Get-Content (Join-Path $workspace 'adapter/result.json') -Raw | ConvertFrom-Json
foreach ($role in @('drawing-representations','presentation-representations')) {
    if ($role -eq 'presentation-representations' -and $SkipSavedViewQualification) { continue }
    $artifact = $result.outputs | Where-Object role -eq $role
    if (!$artifact) { throw "$role missing: $($result.warnings -join ' ')" }
    $archive = [IO.Compression.ZipFile]::OpenRead((Join-Path $workspace $artifact.relativePath))
    try {
        $reader = [IO.StreamReader]::new($archive.GetEntry('manifest.json').Open())
        try { $manifest = $reader.ReadToEnd() | ConvertFrom-Json } finally { $reader.Dispose() }
        $records = if ($role -eq 'drawing-representations') { @($manifest.drawings) } else { @($manifest.views) }
        if ($records.Count -eq 0 -or @($manifest.failures).Count -gt 0) {
            if ($role -eq 'presentation-representations' -and $SkipSavedViewQualification) {
                Write-Warning "Saved-view rendering remains unqualified; see $run"
            } else { throw "$role exports are incomplete: $($manifest.failures | ConvertTo-Json -Compress)" }
        }
    } finally { $archive.Dispose() }
}
$packageDirectory = Join-Path $run 'local-package'; New-Item -ItemType Directory -Path $packageDirectory | Out-Null
Run-Native $preprocessor @((Join-Path $fixtures 'related-drawing.prt'), $packageDirectory) 'drawing-package'
$report = Get-Content (Join-Path $run 'drawing-package.stdout.log') | Where-Object { $_.StartsWith('{') } | Select-Object -Last 1 | ConvertFrom-Json
if (!$report.isolated_reopen_validated -or $report.document_type -ne 'DRAWING' -or @($report.files).Count -ne 2) {
    throw 'Drawing package did not validate exactly the drawing and external model.'
}
foreach ($source in $sources) { if ((Get-FileHash -LiteralPath $source.FullName).Hash -ne $hashes[$source.FullName]) { throw 'Native source bytes changed.' } }
Write-Output "PASS: reference GLB, related PDF bundle, native license probe, drawing isolated reopen and source hashes. Saved-view qualification skipped: $SkipSavedViewQualification. Evidence: $run"
