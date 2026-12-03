param(
    [string]$NxDirectory = 'C:\Program Files\Siemens\NX2506',
    [string]$BuildConfiguration = 'Enhancement',
    [switch]$DrawingsOnly,
    [string]$Dotnet = ''
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$repo = Split-Path $PSScriptRoot -Parent
if (!$Dotnet) { $Dotnet = (Get-Command dotnet -CommandType Application).Source }
$adapter = Join-Path $repo "src\Modelryx.NX.Adapter\bin\$BuildConfiguration\net8.0\Modelryx.NX.Adapter.exe"
$preprocessor = Join-Path $repo 'src\Modelryx.NX.Preprocessor\bin\Release\net8.0\Modelryx.NX.Preprocessor.dll'
$env:MODELRYX_NXOPEN_DIR = Join-Path $NxDirectory 'NXBIN\managed_core'
$env:UGII_BASE_DIR = $NxDirectory
$env:PATH = (Join-Path $NxDirectory 'NXBIN') + ';' + $env:PATH
$env:MODELRYX_NX_NATIVE_ENABLED = 'true'
$run = Join-Path $repo ('artifacts\enhancement-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $run | Out-Null
$checks = New-Object 'System.Collections.Generic.List[string]'
function Assert($condition, [string]$message) { if (!$condition) { throw "Assertion failed: $message" }; $checks.Add($message) }
function Extract([string]$workspace, [string]$rootPath, [string]$name, [string]$arrangement = '', [string]$referenceSet = '', [string[]]$outputs = @('native-snapshot'), [bool]$pdf = $false) {
    $relative = 'evidence/' + $name
    $request = @{contractVersion='1.0'; jobId=[guid]::NewGuid().ToString();workspacePath=$workspace;
        rootPath=$rootPath;snapshotPath="$relative/nx.snapshot.json";outputDirectory="$relative/output";
        requestedOutputs=$outputs;readOnly=$true;arrangement=$arrangement;referenceSet=$referenceSet;
        resultPath="$relative/result.json"}
    $requestPath = Join-Path $workspace ($name + '-request.json')
    $request | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $requestPath
    $start = New-Object Diagnostics.ProcessStartInfo
    $start.FileName = $adapter; $start.Arguments = '--request "' + $requestPath + '"'
    $start.WorkingDirectory = $workspace; $start.UseShellExecute = $false; $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true; $start.RedirectStandardError = $true
    $diagnostics = Join-Path $workspace "$relative/diagnostics"
    New-Item -ItemType Directory -Path $diagnostics -Force | Out-Null
    $start.EnvironmentVariables['UGII_TMP_DIR'] = $diagnostics
    $start.EnvironmentVariables['TEMP'] = $diagnostics; $start.EnvironmentVariables['TMP'] = $diagnostics
    $start.EnvironmentVariables['MODELRYX_NX_DRAWING_ENABLED'] = 'true'
    $start.EnvironmentVariables['MODELRYX_NX_TRACE_ERRORS'] = 'true'
    $start.EnvironmentVariables['MODELRYX_NX_DRAWING_PDF_ENABLED'] = $pdf.ToString()
    $process = [Diagnostics.Process]::Start($start)
    $stdout = $process.StandardOutput.ReadToEndAsync(); $stderr = $process.StandardError.ReadToEndAsync()
    try {
        if (!$process.WaitForExit(240000)) { throw 'Native enhancement job timed out' }
        $text = $stdout.GetAwaiter().GetResult()
        [IO.File]::WriteAllText((Join-Path $workspace ($name + '-result.json')), $text)
        $result = Get-Content -LiteralPath (Join-Path $workspace $request.resultPath) -Raw | ConvertFrom-Json
        $snapshot = $null
        if (Test-Path -LiteralPath (Join-Path $workspace $request.snapshotPath)) {
            $snapshot = Get-Content -LiteralPath (Join-Path $workspace $request.snapshotPath) -Raw | ConvertFrom-Json
        }
        return @{result=$result;snapshot=$snapshot;output=(Join-Path $workspace $request.outputDirectory)}
    } finally {
        if (!$process.HasExited) { & taskkill.exe /PID $process.Id /T /F | Out-Null; $null=$process.WaitForExit(10000) }
        $process.Dispose()
        [IO.File]::WriteAllText((Join-Path $workspace ($name + '-stderr.log')), $stderr.GetAwaiter().GetResult())
    }
}
try {
    if (!$DrawingsOnly) {
    $samples = Join-Path $NxDirectory 'UGOPEN\SampleNXOpenApplications\Java\parts'
    $installedHashes = @{}
    foreach($name in @('toycar_assy.prt','toycar_axle_assy.prt','toycar_axle.prt','toycar_body.prt','toycar_wheel.prt')) {
        $installedHashes[$name] = (Get-FileHash -LiteralPath (Join-Path $samples $name)).Hash
    }
    $zip = Join-Path $run 'assembly.zip'
    $packageText = (& $dotnet $preprocessor (Join-Path $samples 'toycar_assy.prt') $zip --discover-references) -join "`n"
    Assert ($LASTEXITCODE -eq 0) 'Native package discovery succeeded'
    $package = $packageText | ConvertFrom-Json
    $workspace = Join-Path $run 'assembly'
    [IO.Compression.ZipFile]::ExtractToDirectory($zip, $workspace)
    $fixtureRoot = Join-Path $workspace $package.root_logical_path
    $env:MODELRYX_NX_SELECTION_FIXTURE_ROOT = $fixtureRoot
    $fixtureDiagnostics = Join-Path $run 'journal-diagnostics'
    New-Item -ItemType Directory -Path $fixtureDiagnostics | Out-Null
    $env:UGII_TMP_DIR = $fixtureDiagnostics
    $ErrorActionPreference = 'Continue'
    try {
        & (Join-Path $NxDirectory 'NXBIN\run_journal.exe') (Join-Path $PSScriptRoot 'create_native_selection_fixture.py') 2>&1 | Set-Content (Join-Path $run 'selection-fixture.log')
        $fixtureExit = $LASTEXITCODE
    } finally { $ErrorActionPreference = 'Stop' }
    Assert ($fixtureExit -eq 0) 'Created selection fixture in a disposable package'
    $hash = (Get-FileHash -LiteralPath $fixtureRoot).Hash
    $saved = Extract $workspace $package.root_logical_path 'saved'
    Assert ($saved.result.status -ne 'Failed') 'Saved arrangement extracted'
    $selected = Extract $workspace $package.root_logical_path 'service' 'Modelryx_Service'
    Assert ($selected.result.status -ne 'Failed' -and $selected.snapshot.active_arrangement -eq 'Modelryx_Service') 'Requested arrangement activated'
    Assert (@($selected.snapshot.occurrences | Where-Object suppressed).Count -gt @($saved.snapshot.occurrences | Where-Object suppressed).Count) 'Selected arrangement changes suppression evidence'
    $subset = Extract $workspace $package.root_logical_path 'subset' '' 'Modelryx_Subset'
    Assert ($subset.result.status -ne 'Failed' -and $subset.snapshot.active_reference_set -eq 'Modelryx_Subset') 'Requested reference set recorded'
    Assert (@($subset.snapshot.occurrences | Where-Object { !$_.parent_id -and $_.visible }).Count -eq 1) 'Reference set selects exactly one root placement'
    $invalid = Extract $workspace $package.root_logical_path 'invalid' 'Does_Not_Exist'
    Assert ($invalid.result.status -eq 'Failed' -and $invalid.result.error.message -match 'does not exist') 'Unknown arrangement fails explicitly'
    Assert ((Get-FileHash -LiteralPath $fixtureRoot).Hash -eq $hash) 'Selection jobs do not save changes'
    $bundle = Extract $workspace $package.root_logical_path 'owned-bundle' '' '' @('native-snapshot','component-bundle')
    Assert (@($bundle.result.outputs | Where-Object role -eq 'component-bundle').Count -eq 1) 'Assembly-owned body exported alongside component geometry'
    $bundleZip = [IO.Compression.ZipFile]::OpenRead((Join-Path $bundle.output 'component-geometry.zip'))
    try {
        $reader = New-Object IO.StreamReader ($bundleZip.GetEntry('manifest.json').Open())
        try { $manifest = $reader.ReadToEnd() | ConvertFrom-Json } finally {$reader.Dispose()}
        Assert (@($manifest.components | Where-Object { $_.nodeType -eq 'assembly' -and !$_.parentId }).Count -eq 1) 'Root-owned mesh retains assembly root identity'
        Assert (@($manifest.components | Where-Object nodeType -eq 'part').Count -eq 8) 'Owned body does not replace the eight component placements'
    } finally {$bundleZip.Dispose()}
    foreach($name in $installedHashes.Keys) { Assert ((Get-FileHash -LiteralPath (Join-Path $samples $name)).Hash -eq $installedHashes[$name]) 'Installed assembly sources unchanged' }
    }
    foreach($relative in @('DotNet\TitleBlock\DrawingSheet.prt','C++\DrawingCycle\DrawingCycle_sheets.prt')) {
        $source = Join-Path $NxDirectory ('UGOPEN\SampleNXOpenApplications\' + $relative)
        $sourceHash = (Get-FileHash -LiteralPath $source).Hash
        $workspace = Join-Path $run ([IO.Path]::GetFileNameWithoutExtension($source))
        New-Item -ItemType Directory -Path $workspace | Out-Null
        Copy-Item -LiteralPath $source -Destination (Join-Path $workspace 'drawing.prt')
        $drawing = Extract $workspace 'drawing.prt' 'metadata' '' '' @('native-snapshot','drawing-pdf')
        Assert ($drawing.result.status -eq 'Partial' -and $drawing.snapshot.document_type -eq 'drawing') 'Drawing metadata survives disabled optional PDF export'
        Assert (@($drawing.snapshot.drawing_sheets).Count -gt 0) 'Native drawing sheets retained in order'
        Assert (@($drawing.snapshot.drawing_sheets | Where-Object { $_.width_mm -le 0 -or $_.height_mm -le 0 }).Count -eq 0) 'Drawing sheet sizes are positive millimeters'
        $pdf = Extract $workspace 'drawing.prt' 'pdf' '' '' @('native-snapshot','drawing-pdf') $true
        Assert (@($pdf.result.outputs | Where-Object role -eq 'drawing-pdf').Count -eq 1) 'Native drawing PDF exported with explicit enablement'
        Assert ((Get-FileHash -LiteralPath $source).Hash -eq $sourceHash -and (Get-FileHash -LiteralPath (Join-Path $workspace 'drawing.prt')).Hash -eq $sourceHash) 'Drawing sources unchanged'
    }
    $checks | ConvertTo-Json | Set-Content (Join-Path $run 'checks.json')
    Write-Output "PASS: $($checks.Count) native enhancement checks. Evidence: $run"
} catch {
    $checks | ConvertTo-Json | Set-Content (Join-Path $run 'checks.json')
    Write-Output "Failed enhancement evidence: $run"
    throw
}

