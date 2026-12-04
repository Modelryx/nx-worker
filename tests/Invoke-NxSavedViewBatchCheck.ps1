param(
    [string]$NxDirectory = 'C:/Program Files/Siemens/NX2506',
    [string]$BuildConfiguration = 'Parity'
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$workspace = Join-Path $repo ('artifacts/saved-view-batch-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $workspace | Out-Null
$original = Join-Path $NxDirectory 'UGOPEN/SampleNXOpenApplications/Java/parts/toycar_body.prt'
$before = (Get-FileHash -LiteralPath $original).Hash
$source = Join-Path $workspace 'source.prt'
Copy-Item -LiteralPath $original -Destination $source
$request = @{contractVersion='1.0'; jobId=[guid]::NewGuid().ToString(); workspacePath=$workspace;
    rootPath='source.prt'; snapshotPath='adapter/nx.snapshot.json'; outputDirectory='adapter/output';
    resultPath='adapter/result.json'; requestedOutputs=@('native-snapshot','presentation-representations'); readOnly=$true}
$requestPath = Join-Path $workspace 'request.json'
$request | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $requestPath
$diagnostics = Join-Path $workspace 'diagnostics'
New-Item -ItemType Directory -Path $diagnostics | Out-Null
$start = [Diagnostics.ProcessStartInfo]::new((Join-Path $repo "src/Modelryx.NX.Adapter/bin/$BuildConfiguration/net8.0/Modelryx.NX.Adapter.exe"))
$start.UseShellExecute=$false; $start.CreateNoWindow=$true
$start.RedirectStandardOutput=$true; $start.RedirectStandardError=$true
$start.WorkingDirectory=$workspace
$start.ArgumentList.Add('--request'); $start.ArgumentList.Add($requestPath)
$start.Environment['UGII_BASE_DIR']=$NxDirectory
$start.Environment['PATH']=(Join-Path $NxDirectory 'NXBIN') + ';' + $env:PATH
$start.Environment['MODELRYX_NXOPEN_DIR']=Join-Path $NxDirectory 'NXBIN/managed_core'
$start.Environment['MODELRYX_NX_NATIVE_ENABLED']='true'
$start.Environment['MODELRYX_NX_SAVED_VIEWS_ENABLED']='true'
foreach ($name in @('TEMP','TMP','UGII_TMP_DIR')) { $start.Environment[$name]=$diagnostics }
$process=[Diagnostics.Process]::Start($start)
$stdout=$process.StandardOutput.ReadToEndAsync(); $stderr=$process.StandardError.ReadToEndAsync()
try {
    if (!$process.WaitForExit(120000)) { throw 'Native batch check timed out.' }
    [IO.File]::WriteAllText((Join-Path $workspace 'stdout.log'),$stdout.GetAwaiter().GetResult())
    [IO.File]::WriteAllText((Join-Path $workspace 'stderr.log'),$stderr.GetAwaiter().GetResult())
    $result=Get-Content (Join-Path $workspace 'adapter/result.json') -Raw | ConvertFrom-Json
    if ($process.ExitCode -ne 0 -or $result.status -ne 'Partial' -or $result.error.code -ne 'NX_GRAPHICS_SESSION_REQUIRED') {
        throw "Expected explicit batch graphics refusal; see $workspace"
    }
    if (@($result.outputs).Count -ne 1 -or $result.outputs[0].role -ne 'native-snapshot') {
        throw 'Batch refusal must preserve native evidence without publishing an empty image bundle.'
    }
    if ((Get-FileHash -LiteralPath $original).Hash -ne $before -or (Get-FileHash -LiteralPath $source).Hash -ne $before) {
        throw 'Native source bytes changed.'
    }
    "PASS: batch graphics refusal preserves native snapshot and source bytes. Evidence: $workspace"
} finally {
    if (!$process.HasExited) { $process.Kill($true); $process.WaitForExit() }
    $process.Dispose()
}
