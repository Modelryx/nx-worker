[CmdletBinding()]
param(
    [string]$NxDirectory = 'C:\Program Files\Siemens\NX2506',
    [string]$Dotnet = '',
    [string]$BuildConfiguration = 'Release'
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$repo = Split-Path $PSScriptRoot -Parent
if (!$Dotnet) { $Dotnet = (Get-Command dotnet -CommandType Application).Source }
$adapter = Join-Path $repo "src\Modelryx.NX.Adapter\bin\$BuildConfiguration\net8.0\Modelryx.NX.Adapter.exe"
$preprocessor = Join-Path $repo 'src\Modelryx.NX.Preprocessor\bin\Release\net8.0\Modelryx.NX.Preprocessor.dll'
$samples = Join-Path $NxDirectory 'UGOPEN\SampleNXOpenApplications\Java\parts'
$run = Join-Path $repo ('artifacts\component-bundle-' + [guid]::NewGuid().ToString('N'))
$workspace = Join-Path $run 'workspace'
$source = Join-Path $workspace 'source'
New-Item -ItemType Directory -Path $source -Force | Out-Null
$hashes = @{}
foreach ($name in @('toycar_assy.prt','toycar_axle_assy.prt','toycar_axle.prt','toycar_body.prt','toycar_wheel.prt')) {
    $hashes[$name] = (Get-FileHash -LiteralPath (Join-Path $samples $name)).Hash
}
$previous = @{}
foreach ($name in @('MODELRYX_NXOPEN_DIR','MODELRYX_NX_NATIVE_ENABLED','UGII_BASE_DIR','PATH')) {
    $previous[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
}
$process = $null
function Assert($condition, [string]$message) { if (!$condition) { throw "Assertion failed: $message" } }
try {
    $env:MODELRYX_NXOPEN_DIR = Join-Path $NxDirectory 'NXBIN\managed_core'
    $env:MODELRYX_NX_NATIVE_ENABLED = 'true'
    $env:UGII_BASE_DIR = $NxDirectory
    $env:PATH = (Join-Path $NxDirectory 'NXBIN') + ';' + $env:PATH
    $package = Join-Path $run 'assembly.zip'
    $packageText = (& $Dotnet $preprocessor (Join-Path $samples 'toycar_assy.prt') $package --discover-references) -join "`n"
    Assert ($LASTEXITCODE -eq 0) 'native package discovery succeeded'
    [IO.File]::WriteAllText((Join-Path $run 'package.json'), $packageText)
    $packageInfo = $packageText | ConvertFrom-Json
    $zip = [IO.Compression.ZipFile]::OpenRead($package)
    try {
        foreach ($entry in $zip.Entries) {
            $target = [IO.Path]::GetFullPath((Join-Path $source $entry.FullName))
            Assert ($target.StartsWith($source + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) 'package entry stays in source workspace'
        }
    } finally { $zip.Dispose() }
    [IO.Compression.ZipFile]::ExtractToDirectory($package, $source)
    $id = [guid]::NewGuid()
    $request = @{
        contractVersion='1.0'; jobId=$id; workspacePath=$workspace
        rootPath=('source/' + $packageInfo.root_logical_path)
        snapshotPath='adapter/nx.snapshot.json'; outputDirectory='adapter/output'
        requestedOutputs=@('native-snapshot','component-bundle','step'); readOnly=$true
    }
    $requestPath = Join-Path $workspace 'request.json'
    [IO.File]::WriteAllText($requestPath, ($request | ConvertTo-Json -Depth 10))
    $start = New-Object Diagnostics.ProcessStartInfo
    $start.FileName = $adapter
    $start.Arguments = '--request "' + $requestPath + '"'
    $start.WorkingDirectory = $workspace
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $diagnostics = Join-Path $workspace 'diagnostics'
    New-Item -ItemType Directory -Path $diagnostics | Out-Null
    foreach ($name in @('UGII_TMP_DIR','TEMP','TMP')) { $start.EnvironmentVariables[$name] = $diagnostics }
    $process = [Diagnostics.Process]::Start($start)
    $stdout = $process.StandardOutput.ReadToEndAsync()
    $stderr = $process.StandardError.ReadToEndAsync()
    $deadline = [DateTime]::UtcNow.AddMinutes(5)
    while (!$process.WaitForExit(1000)) { if ([DateTime]::UtcNow -gt $deadline) { throw 'Component exporter timed out.' } }
    $resultText = $stdout.GetAwaiter().GetResult()
    [IO.File]::WriteAllText((Join-Path $run 'adapter-result.json'), $resultText)
    [IO.File]::WriteAllText((Join-Path $run 'adapter-stderr.log'), $stderr.GetAwaiter().GetResult())
    $result = $resultText | ConvertFrom-Json
    Assert ($process.ExitCode -eq 0) 'adapter process succeeded'
    Assert (@($result.outputs | Where-Object role -eq 'step').Count -eq 1) ('whole-assembly STEP exists: ' + ($result.warnings -join ' '))
    $bundleOutput = @($result.outputs | Where-Object role -eq 'component-bundle')
    Assert ($bundleOutput.Count -eq 1) ('component bundle exists: ' + ($result.warnings -join ' '))
    $bundle = Join-Path $workspace $bundleOutput[0].relativePath
    $snapshot = Get-Content -LiteralPath (Join-Path $workspace 'adapter\nx.snapshot.json') -Raw | ConvertFrom-Json
    $archive = [IO.Compression.ZipFile]::OpenRead($bundle)
    try {
        $reader = New-Object IO.StreamReader ($archive.GetEntry('manifest.json').Open())
        try { $manifest = $reader.ReadToEnd() | ConvertFrom-Json } finally { $reader.Dispose() }
        Assert ($manifest.geometryUnits -eq 'millimeter') 'component geometry declares millimeters for negotiated conversion'
        Assert (@($manifest.components).Count -eq 8) 'toycar retains eight visible leaf placements'
        Assert (@($manifest.components.occurrenceId | Select-Object -Unique).Count -eq 8) 'placement IDs remain distinct'
        Assert (@($manifest.components.file | Select-Object -Unique).Count -eq 3) 'three prototypes share STEP geometry across placements'
        foreach ($component in $manifest.components) {
            Assert ($component.transformUnits -eq 'millimeter' -and @($component.transform).Count -eq 16) 'world placement uses explicit millimeter affine matrix'
            Assert ($component.partId -and $component.occurrenceId -and $component.nodeType -eq 'part') 'converter identities match native evidence'
            $native = @($snapshot.occurrences | Where-Object id -eq $component.occurrenceId)
            Assert ($native.Count -eq 1 -and $native[0].prototype_id -eq $component.partId) 'bundle identity is exactly the corresponding native placement/prototype'
            Assert ($native[0].bom -and $native[0].color -and @($component.color).Count -eq 4) 'native BOM and occurrence appearance are retained'
        }
        foreach ($file in @($manifest.components.file | Select-Object -Unique)) {
            $reader = New-Object IO.StreamReader ($archive.GetEntry($file).Open())
            try { $step = $reader.ReadToEnd() } finally { $reader.Dispose() }
            Assert ($step -match 'ISO-10303-21;' -and $step -match 'END-ISO-10303-21;') 'prototype STEP envelope is complete'
        }
        [IO.File]::WriteAllText((Join-Path $run 'components.json'), ($manifest | ConvertTo-Json -Depth 15))
    } finally { $archive.Dispose() }
    foreach ($name in $hashes.Keys) {
        Assert ((Get-FileHash -LiteralPath (Join-Path $samples $name)).Hash -eq $hashes[$name]) 'installed native samples unchanged'
    }
    foreach ($file in $packageInfo.files) {
        Assert ((Get-FileHash -LiteralPath (Join-Path $source $file.logicalPath)).Hash.ToLowerInvariant() -eq $file.sha256) 'reconstructed source copies unchanged'
    }
    Write-Output "PASS: native component bundle has eight placements and three STEP prototypes. Evidence: $run"
} finally {
    if ($process -and !$process.HasExited) { & taskkill.exe /PID $process.Id /T /F | Out-Null }
    if ($process) { $process.Dispose() }
    foreach ($name in $previous.Keys) { [Environment]::SetEnvironmentVariable($name, $previous[$name], 'Process') }
}

