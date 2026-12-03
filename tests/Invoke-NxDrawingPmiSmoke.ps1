param(
    [Parameter(Mandatory=$true)][string]$FixtureDirectory,
    [string]$NxDirectory = 'C:\Program Files\Siemens\NX2506',
    [string]$BuildConfiguration = 'Enhancement',
    [string]$RuntimeDirectory = ''
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$artifacts = [IO.Path]::GetFullPath((Join-Path $repo 'nx_worker\artifacts')) + [IO.Path]::DirectorySeparatorChar
$fixture = [IO.Path]::GetFullPath($FixtureDirectory)
if (!$fixture.StartsWith($artifacts, [StringComparison]::OrdinalIgnoreCase)) { throw 'Use generated artifact fixtures.' }
$expected = Get-Content -LiteralPath (Join-Path $fixture 'expected.json') -Raw | ConvertFrom-Json
if ($expected.provenance -ne 'Generated drawing/PMI qualification geometry; no user CAD inputs') { throw 'Unexpected fixture provenance.' }
$run = Join-Path $repo ('nx_worker\artifacts\drawing-pmi-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $run | Out-Null
Copy-Item -LiteralPath (Join-Path $fixture 'expected.json') -Destination (Join-Path $run 'expected.json')
$adapter = Join-Path $repo "nx_worker\src\Modelryx.NX.Adapter\bin\$BuildConfiguration\net8.0\Modelryx.NX.Adapter.exe"
if ($RuntimeDirectory) { $adapter = Join-Path ([IO.Path]::GetFullPath($RuntimeDirectory)) 'adapter\Modelryx.NX.Adapter.exe' }
@{buildConfiguration=$BuildConfiguration;nxDirectory=$NxDirectory;fixtureDirectory=$fixture;
    adapterExecutableSha256=(Get-FileHash -LiteralPath $adapter).Hash;
    adapterAssemblySha256=(Get-FileHash -LiteralPath ([IO.Path]::ChangeExtension($adapter, '.dll'))).Hash;
    fixtureManifestSha256=(Get-FileHash -LiteralPath (Join-Path $fixture 'expected.json')).Hash;
    startedAt=[DateTimeOffset]::UtcNow.ToString('o');productionQualified=$false
} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $run 'verification-context.json')
$env:UGII_BASE_DIR = $NxDirectory
$env:PATH = (Join-Path $NxDirectory 'NXBIN') + ';' + $env:PATH
$checks = @()
function Extract([string]$workspace, [string]$filename, [string]$mode, [bool]$pdf) {
    $relative = 'evidence/' + $mode
    $request = @{contractVersion='1.0';jobId=[guid]::NewGuid().ToString();workspacePath=$workspace;
        rootPath=$filename;snapshotPath="$relative/nx.snapshot.json";outputDirectory="$relative/output";
        requestedOutputs=@('native-snapshot','drawing-pdf');readOnly=$true;resultPath="$relative/result.json"}
    $requestPath = Join-Path $workspace ($mode + '-request.json')
    $request | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $requestPath
    $diagnostics = Join-Path $workspace "$relative/diagnostics"
    New-Item -ItemType Directory -Path $diagnostics -Force | Out-Null
    $start = New-Object Diagnostics.ProcessStartInfo
    $start.FileName=$adapter; $start.Arguments='--request "' + $requestPath + '"'
    $start.WorkingDirectory=$workspace; $start.UseShellExecute=$false; $start.CreateNoWindow=$true
    $start.RedirectStandardOutput=$true; $start.RedirectStandardError=$true
    $start.EnvironmentVariables['MODELRYX_NXOPEN_DIR'] = Join-Path $NxDirectory 'NXBIN\managed_core'
    $start.EnvironmentVariables['MODELRYX_NX_NATIVE_ENABLED'] = 'true'
    $start.EnvironmentVariables['MODELRYX_NX_DRAWING_ENABLED'] = 'true'
    $start.EnvironmentVariables['MODELRYX_NX_DRAWING_PDF_ENABLED'] = $pdf.ToString()
    $start.EnvironmentVariables['MODELRYX_NX_TRACE_ERRORS'] = 'true'
    foreach($key in @('TEMP','TMP','UGII_TMP_DIR')) { $start.EnvironmentVariables[$key]=$diagnostics }
    $process=[Diagnostics.Process]::Start($start)
    $stdout=$process.StandardOutput.ReadToEndAsync(); $stderr=$process.StandardError.ReadToEndAsync()
    try {
        if (!$process.WaitForExit(240000)) { throw 'Native drawing qualification timed out.' }
        if (!(Test-Path -LiteralPath (Join-Path $workspace $request.resultPath))) { throw 'Adapter omitted its result file.' }
        return Get-Content -LiteralPath (Join-Path $workspace $request.resultPath) -Raw | ConvertFrom-Json
    } finally {
        if (!$process.HasExited) { & taskkill.exe /PID $process.Id /T /F | Out-Null; $null=$process.WaitForExit(10000) }
        [IO.File]::WriteAllText((Join-Path $workspace ($mode + '-stdout.log')), $stdout.GetAwaiter().GetResult())
        [IO.File]::WriteAllText((Join-Path $workspace ($mode + '-stderr.log')), $stderr.GetAwaiter().GetResult())
        $process.Dispose()
    }
}
try {
    foreach($document in $expected.documents) {
        if ([IO.Path]::GetFileName($document.filename) -ne $document.filename) { throw 'Unsafe fixture filename.' }
        $source=Join-Path $fixture $document.filename
        $hash=(Get-FileHash -LiteralPath $source).Hash
        $workspace=Join-Path $run ([IO.Path]::GetFileNameWithoutExtension($document.filename))
        New-Item -ItemType Directory -Path $workspace | Out-Null
        Copy-Item -LiteralPath $source -Destination (Join-Path $workspace $document.filename)
        $metadata=Extract $workspace $document.filename 'metadata' $false
        if ($metadata.status -ne 'Partial' -or !(Test-Path -LiteralPath (Join-Path $workspace 'evidence/metadata/nx.snapshot.json'))) {
            throw 'Disabled optional PDF must preserve native drawing/PMI evidence.'
        }
        $result=Extract $workspace $document.filename 'pdf' $true
        if ($result.status -eq 'Failed' -or @($result.outputs | Where-Object role -eq 'drawing-pdf').Count -ne 1) {
            throw ('Native drawing/PDF extraction failed: ' + $result.error.message)
        }
        if ((Get-FileHash -LiteralPath $source).Hash -ne $hash -or
            (Get-FileHash -LiteralPath (Join-Path $workspace $document.filename)).Hash -ne $hash) {
            throw 'Native extraction modified a fixture.'
        }
        $checks += @{document=$document.filename;optionalPdfFailurePreservesEvidence=$true;nativePdf=$true;sourceHashesUnchanged=$true}
        Write-Output "PASS: $($document.filename) native drawing/PMI/PDF processing"
    }
    $checks | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $run 'checks.json')
    Write-Output "PASS: native drawing/PMI boundary checks. Evidence: $run"
} catch {
    Write-Output "Failed drawing/PMI evidence: $run"
    throw
}

