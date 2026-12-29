param(
    [string]$NxDirectory = 'C:/Program Files/Siemens/NX2506',
    [string]$BuildConfiguration = 'Release',
    [string]$FixtureDirectory = '',
    [switch]$SkipSelections,
    [switch]$IncludePreprocessor
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$run = Join-Path $repo ('artifacts/assembly-semantics-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $run | Out-Null
$diagnostics = Join-Path $run 'diagnostics'
New-Item -ItemType Directory -Path $diagnostics | Out-Null
$fixture = Join-Path $run 'fixture'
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
    $existingFixture = [IO.Path]::GetFullPath($FixtureDirectory)
    $artifacts = [IO.Path]::GetFullPath((Join-Path $repo 'artifacts')) + [IO.Path]::DirectorySeparatorChar
    if (!$existingFixture.StartsWith($artifacts, [StringComparison]::OrdinalIgnoreCase) -or
        !(Test-Path -LiteralPath (Join-Path $existingFixture 'fixture.json'))) {
        throw 'Reuse requires a generated qualification fixture below artifacts.'
    }
    New-Item -ItemType Directory -Path $fixture | Out-Null
    Get-ChildItem -LiteralPath $existingFixture -Filter '*.prt' -File | ForEach-Object {
        Copy-Item -LiteralPath $_.FullName -Destination $fixture
    }
} else {
    Run-Owned $journal @((Join-Path $PSScriptRoot 'create_native_publication_fixture.py')) 'create-assembly' @{
        MODELRYX_NX_PUBLICATION_FIXTURE_DIRECTORY = $fixture
    }
}
$source = Join-Path $fixture 'qualification-assembly.prt'
if (!$SkipSelections) {
    Run-Owned $journal @((Join-Path $PSScriptRoot 'create_native_selection_fixture.py')) 'create-selections' @{
        MODELRYX_NX_SELECTION_FIXTURE_ROOT = $source
    }
}
$hashes = @{}
Get-ChildItem -LiteralPath $fixture -Filter '*.prt' | ForEach-Object { $hashes[$_.FullName] = (Get-FileHash -LiteralPath $_.FullName).Hash }
$adapter = Join-Path $repo "src/Modelryx.NX.Adapter/bin/$BuildConfiguration/net8.0/Modelryx.NX.Adapter.exe"
$results = @()
$cases = if ($SkipSelections) { @(@{name='default'; volume=12000.0; arrangement=$null; referenceSet=$null}) } else { @(
    @{name='default'; volume=12125.0; arrangement=$null; referenceSet=$null},
    @{name='subset'; volume=6000.0; arrangement=$null; referenceSet='Modelryx_Subset'},
    @{name='service'; volume=6125.0; arrangement='Modelryx_Service'; referenceSet=$null}
) }
foreach ($case in $cases) {
    $name = $case.name
    $request = @{
        contractVersion='1.0'; jobId=[guid]::NewGuid().ToString(); workspacePath=$run
        rootPath='fixture/qualification-assembly.prt'; snapshotPath="adapter/$name/nx.snapshot.json"
        outputDirectory="adapter/$name/output"; resultPath="adapter/$name/result.json"
        requestedOutputs=@('native-snapshot'); readOnly=$true
        arrangement=$case.arrangement; referenceSet=$case.referenceSet
    }
    $requestPath = Join-Path $run "$name-request.json"
    $request | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $requestPath
    Run-Owned $adapter @('--request', $requestPath) $name
    $snapshot = Get-Content -LiteralPath (Join-Path $run $request.snapshotPath) -Raw | ConvertFrom-Json
    if ($null -eq $snapshot.physical -or [math]::Abs($snapshot.physical.volume_mm3 - $case.volume) -gt 0.01) {
        throw "$name volume must be $($case.volume), got $($snapshot.physical.volume_mm3); evidence: $run"
    }
    if ($null -eq $snapshot.physical.mass_kg -or $snapshot.occurrences.id -match '^nx-root/[0-9]+:') {
        throw "Native physical evidence or stable occurrence identity is missing: $run"
    }
    $results += @{case=$name; expectedVolume=$case.volume; actualVolume=$snapshot.physical.volume_mm3; massKg=$snapshot.physical.mass_kg}
}
if ($IncludePreprocessor) {
    $preprocessing = Join-Path $run 'local-preprocess'
    New-Item -ItemType Directory -Path $preprocessing | Out-Null
    $preprocessor = Join-Path $repo "src/Modelryx.NX.Preprocessor/bin/$BuildConfiguration/net8.0/Modelryx.NX.Preprocessor.exe"
    Run-Owned $preprocessor @($source, $preprocessing) 'local-preprocessor'
    $metadata = Get-Content -LiteralPath (Join-Path $preprocessing 'part-metadata.json') -Raw | ConvertFrom-Json
    $progress = Get-Content -LiteralPath (Join-Path $preprocessing 'analysis-status.json') -Raw | ConvertFrom-Json
    $partsOnly = @(($metadata.assembly.bom_views | Where-Object type -eq 'PARTS_ONLY').rows)
    if ($progress.stage -ne 'complete' -or !(Test-Path -LiteralPath (Join-Path $preprocessing 'cad-package.zip')) -or
        $partsOnly.Count -ne 1 -or $partsOnly[0].quantity -ne 2) { throw "Native local metadata/BOM contract failed: $run" }
}
foreach ($entry in $hashes.GetEnumerator()) {
    if ((Get-FileHash -LiteralPath $entry.Key).Hash -ne $entry.Value) { throw "Authoritative fixture bytes changed: $($entry.Key)" }
}
$results | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $run 'verified.json')
Write-Output "PASS: $($results.Count) native physical cases and source immutability. Evidence: $run"
