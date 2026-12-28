param(
    [string]$NxDirectory = 'C:/Program Files/Siemens/NX2506',
    [string]$BuildConfiguration = 'Release',
    [string]$FixtureDirectory = ''
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$run = Join-Path $repo ('artifacts/assembly-step-fallback-' + [guid]::NewGuid().ToString('N'))
$fixture = Join-Path $run 'fixture'
$diagnostics = Join-Path $run 'diagnostics'
New-Item -ItemType Directory -Path $diagnostics | Out-Null
function Run-Owned([string]$executable, [string[]]$arguments, [string]$label, [hashtable]$extra = @{}) {
    Write-Output "Running $label"
    $start = [Diagnostics.ProcessStartInfo]::new($executable)
    $start.UseShellExecute = $false; $start.CreateNoWindow = $true; $start.WindowStyle = 'Hidden'
    $start.WorkingDirectory = $run
    $start.RedirectStandardOutput = $true; $start.RedirectStandardError = $true
    foreach ($argument in $arguments) { $start.ArgumentList.Add($argument) }
    $start.Environment['UGII_BASE_DIR'] = $NxDirectory
    $start.Environment['PATH'] = (Join-Path $NxDirectory 'NXBIN') + ';' + $env:PATH
    $start.Environment['MODELRYX_NXOPEN_DIR'] = Join-Path $NxDirectory 'NXBIN/managed_core'
    $start.Environment['MODELRYX_NX_NATIVE_ENABLED'] = 'true'
    foreach ($name in @('TEMP', 'TMP', 'UGII_TMP_DIR')) { $start.Environment[$name] = $diagnostics }
    foreach ($entry in $extra.GetEnumerator()) { $start.Environment[$entry.Key] = [string]$entry.Value }
    $process = [Diagnostics.Process]::Start($start)
    $stdout = $process.StandardOutput.ReadToEndAsync(); $stderr = $process.StandardError.ReadToEndAsync()
    try {
        if (!$process.WaitForExit(180000)) { throw "$label timed out; evidence: $run" }
        if ($process.ExitCode -ne 0) { throw "$label failed with exit code $($process.ExitCode); evidence: $run" }
    } finally {
        if (!$process.HasExited) { $process.Kill($true); $process.WaitForExit() }
        [IO.File]::WriteAllText((Join-Path $run "$label.stdout.log"), $stdout.GetAwaiter().GetResult())
        [IO.File]::WriteAllText((Join-Path $run "$label.stderr.log"), $stderr.GetAwaiter().GetResult())
        $process.Dispose()
    }
}
$journal = Join-Path $NxDirectory 'NXBIN/run_journal.exe'
if ($FixtureDirectory) {
    $existing = [IO.Path]::GetFullPath($FixtureDirectory)
    $artifacts = [IO.Path]::GetFullPath((Join-Path $repo 'artifacts')) + [IO.Path]::DirectorySeparatorChar
    if (!$existing.StartsWith($artifacts, [StringComparison]::OrdinalIgnoreCase) -or
        !(Test-Path -LiteralPath (Join-Path $existing 'fixture.json'))) { throw 'Reuse requires a generated fixture below artifacts.' }
    New-Item -ItemType Directory -Path $fixture | Out-Null
    foreach ($file in Get-ChildItem -LiteralPath $existing -File) { Copy-Item -LiteralPath $file.FullName -Destination $fixture }
} else {
    Run-Owned $journal @((Join-Path $PSScriptRoot 'create_native_publication_fixture.py')) 'create-assembly' @{
        MODELRYX_NX_PUBLICATION_FIXTURE_DIRECTORY = $fixture
    }
}
$source = Join-Path $fixture 'qualification-assembly.prt'
Run-Owned $journal @((Join-Path $PSScriptRoot 'create_native_promoted_fixture.py')) 'promote' @{
    MODELRYX_NX_PROMOTED_FIXTURE_ROOT = $source
}
$hashes = @{}
foreach ($file in Get-ChildItem -LiteralPath $fixture -Filter '*.prt') { $hashes[$file.FullName] = (Get-FileHash -LiteralPath $file.FullName).Hash }
$request = @{
    contractVersion='1.0'; jobId=[guid]::NewGuid().ToString(); workspacePath=$run
    rootPath='fixture/qualification-assembly.prt'; snapshotPath='adapter/nx.snapshot.json'
    outputDirectory='adapter/output'; resultPath='adapter/result.json'
    requestedOutputs=@('native-snapshot', 'component-bundle', 'step'); readOnly=$true
}
$requestPath = Join-Path $run 'request.json'
$request | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $requestPath
$adapter = Join-Path $repo "src/Modelryx.NX.Adapter/bin/$BuildConfiguration/net8.0/Modelryx.NX.Adapter.exe"
Run-Owned $adapter @('--request', $requestPath) 'export'
$result = Get-Content -LiteralPath (Join-Path $run $request.resultPath) -Raw | ConvertFrom-Json
$step = Join-Path $run 'adapter/output/model.step'
if ($result.status -ne 'partial' -or 'step' -notin $result.outputs.role -or
    'native-snapshot' -notin $result.outputs.role -or 'component-bundle' -in $result.outputs.role -or
    !($result.warnings -match 'promot') -or !(Test-Path -LiteralPath $step)) {
    throw "Native promoted geometry must reject components but retain whole-assembly STEP: $run"
}
$text = [IO.File]::ReadAllText($step)
if ($text -notmatch 'MANIFOLD_SOLID_BREP' -or $text -notmatch 'END-ISO-10303-21;') { throw "No complete solid STEP geometry: $run" }
$stepHash = (Get-FileHash -LiteralPath $step).Hash
$roundtrip = Join-Path $run 'roundtrip'
New-Item -ItemType Directory -Path $roundtrip | Out-Null
$imported = Join-Path $roundtrip 'imported.prt'
Run-Owned $journal @((Join-Path $PSScriptRoot 'import_native_test_step.py')) 'import-step' @{
    MODELRYX_NX_TEST_STEP_INPUT = $step; MODELRYX_NX_TEST_STEP_OUTPUT = $imported
}
$importRequest = @{
    contractVersion='1.0'; jobId=[guid]::NewGuid().ToString(); workspacePath=$roundtrip
    rootPath='imported.prt'; snapshotPath='adapter/nx.snapshot.json'; outputDirectory='adapter/output'
    resultPath='adapter/result.json'; requestedOutputs=@('native-snapshot'); readOnly=$true
}
$importRequestPath = Join-Path $roundtrip 'request.json'
$importRequest | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $importRequestPath
Run-Owned $adapter @('--request', $importRequestPath) 'measure-imported-step'
$geometry = Get-Content -LiteralPath (Join-Path $roundtrip $importRequest.snapshotPath) -Raw | ConvertFrom-Json
if ([math]::Abs($geometry.physical.volume_mm3 - 12000.0) -gt 0.01 -or $geometry.topology.solid_count -ne 2 -or
    (Get-FileHash -LiteralPath $step).Hash -ne $stepHash) { throw "Whole-assembly STEP lost native solids or placements: $run" }

# An incomplete copy must not become a deceptively complete whole-model preview.
$missing = Join-Path $run 'missing-component'
New-Item -ItemType Directory -Path $missing | Out-Null
Copy-Item -LiteralPath $source -Destination $missing
$missingRequest = @{
    contractVersion='1.0'; jobId=[guid]::NewGuid().ToString(); workspacePath=$missing
    rootPath='qualification-assembly.prt'; snapshotPath='adapter/nx.snapshot.json'; outputDirectory='adapter/output'
    resultPath='adapter/result.json'; requestedOutputs=@('native-snapshot', 'step'); readOnly=$true
}
$missingRequestPath = Join-Path $missing 'request.json'
$missingRequest | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $missingRequestPath
Run-Owned $adapter @('--request', $missingRequestPath) 'missing-component'
$missingResult = Get-Content -LiteralPath (Join-Path $missing $missingRequest.resultPath) -Raw | ConvertFrom-Json
if ('step' -in $missingResult.outputs.role -or !($missingResult.warnings -match 'requires all requested components to load')) {
    throw "Missing components must prevent whole-assembly STEP publication: $run"
}
foreach ($entry in $hashes.GetEnumerator()) {
    if ((Get-FileHash -LiteralPath $entry.Key).Hash -ne $entry.Value) { throw "Source changed: $($entry.Key)" }
}
@{componentExport='rejected-promotion'; wholeAssemblyStep='validated'; stepBytes=(Get-Item -LiteralPath $step).Length;
    roundtripVolumeMm3=$geometry.physical.volume_mm3; roundtripSolids=$geometry.topology.solid_count;
    missingComponents='step-rejected'; sourceUnchanged=$true} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $run 'verified.json')
Write-Output "PASS: promoted assembly STEP preserves two solids and 12000 mm3; incomplete loads rejected and source bytes unchanged. Evidence: $run"
