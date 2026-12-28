param(
    [string]$NxDirectory='C:/Program Files/Siemens/NX',
    [string]$BuildConfiguration='Parity',
    [switch]$ExplodedAssembly,
    [switch]$SelectionFixture,
    [string]$FixtureDirectory='',
    [string]$Arrangement='',
    [string]$ReferenceSet=''
)
$ErrorActionPreference='Stop'
if (($SelectionFixture -or $Arrangement) -and !$ExplodedAssembly) { throw 'Arrangement qualification requires -ExplodedAssembly.' }
$repo=Split-Path $PSScriptRoot -Parent
$workspace=Join-Path $repo ('artifacts/saved-view-graphical-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $workspace | Out-Null
$diagnostics=Join-Path $workspace 'diagnostics'; New-Item -ItemType Directory -Path $diagnostics | Out-Null
$fixture=Join-Path $workspace 'fixture'
function New-NxProcess([string]$executable) {
    $start=[Diagnostics.ProcessStartInfo]::new($executable)
    $start.UseShellExecute=$false; $start.CreateNoWindow=$true; $start.WindowStyle='Hidden'
    $start.WorkingDirectory=$workspace
    $start.RedirectStandardOutput=$true; $start.RedirectStandardError=$true
    $start.Environment['UGII_BASE_DIR']=$NxDirectory
    $start.Environment['PATH']=(Join-Path $NxDirectory 'NXBIN') + ';' + $env:PATH
    $start.Environment['MODELRYX_NXOPEN_DIR']=Join-Path $NxDirectory 'NXBIN/managed_core'
    $start.Environment['MODELRYX_NX_NATIVE_ENABLED']='true'
    foreach($name in @('TEMP','TMP','UGII_TMP_DIR')) { $start.Environment[$name]=$diagnostics }
    return $start
}
if ($FixtureDirectory) {
    $existingFixture=[IO.Path]::GetFullPath($FixtureDirectory)
    $artifactRoot=[IO.Path]::GetFullPath((Join-Path $repo 'artifacts')) + [IO.Path]::DirectorySeparatorChar
    if (!$existingFixture.StartsWith($artifactRoot,[StringComparison]::OrdinalIgnoreCase) -or
        !(Test-Path -LiteralPath (Join-Path $existingFixture 'graphics-fixture.ready'))) {
        throw 'Reuse requires a generated graphical fixture below this checkout artifacts directory.'
    }
    Copy-Item -LiteralPath $existingFixture -Destination $fixture -Recurse
} else {
$start=New-NxProcess (Join-Path $NxDirectory 'NXBIN/run_journal.exe')
$start.Environment['MODELRYX_NX_TEST_FIXTURE_DIRECTORY']=$fixture
$start.Environment['MODELRYX_NX_TEST_EXPLOSION']=$ExplodedAssembly.ToString().ToLowerInvariant()
$start.Environment['MODELRYX_NX_TEST_SELECTION']=$SelectionFixture.ToString().ToLowerInvariant()
$start.ArgumentList.Add((Join-Path $PSScriptRoot 'create_native_graphics_fixture.py'))
$process=[Diagnostics.Process]::Start($start)
$stdout=$process.StandardOutput.ReadToEndAsync(); $stderr=$process.StandardError.ReadToEndAsync()
try {
    if(!$process.WaitForExit(120000)) { throw 'Fixture creation timed out.' }
    if($process.ExitCode -ne 0 -or !(Test-Path (Join-Path $fixture 'graphics-fixture.ready'))) {
        throw "Fixture generation failed: $workspace"
    }
} finally {
    if(!$process.HasExited){$process.Kill($true);$process.WaitForExit()}
    [IO.File]::WriteAllText((Join-Path $workspace 'fixture.stdout.log'),$stdout.GetAwaiter().GetResult())
    [IO.File]::WriteAllText((Join-Path $workspace 'fixture.stderr.log'),$stderr.GetAwaiter().GetResult())
    $process.Dispose()
}
}
$rootPath=if($ExplodedAssembly){'fixture/assembly/qualification-assembly.prt'}else{'fixture/metric-block.prt'}
$hashes=@{}
Get-ChildItem $fixture -Recurse -Filter '*.prt' -File | ForEach-Object { $hashes[$_.FullName]=(Get-FileHash -LiteralPath $_.FullName).Hash }
$request=@{contractVersion='1.0';jobId=[guid]::NewGuid().ToString();workspacePath=$workspace;
    rootPath=$rootPath;snapshotPath='adapter/nx.snapshot.json';outputDirectory='adapter/output';
    resultPath='adapter/result.json';requestedOutputs=@('native-snapshot','presentation-representations');readOnly=$true}
if ($Arrangement) { $request.arrangement=$Arrangement }
if ($ReferenceSet) { $request.referenceSet=$ReferenceSet }
$requestPath=Join-Path $workspace 'request.json';$request|ConvertTo-Json -Depth 8|Set-Content -LiteralPath $requestPath
$start=New-NxProcess (Join-Path $NxDirectory 'NXBIN/ugraf.exe')
$start.ArgumentList.Add('-nx')
$hostDirectory=Join-Path $workspace 'graphics-host';New-Item -ItemType Directory -Path $hostDirectory|Out-Null
Get-ChildItem (Join-Path $repo "src/Modelryx.NX.Adapter/bin/$BuildConfiguration/net8.0") -Filter 'Modelryx.NX.*' -File |
    Where-Object {$_.Extension -eq '.dll' -or $_.Name.EndsWith('.deps.json') -or $_.Name.EndsWith('.runtimeconfig.json')} |
    ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination $hostDirectory }
$start.Environment['USER_STARTUP']=Join-Path $hostDirectory 'Modelryx.NX.Adapter.dll'
$start.Environment['MODELRYX_NX_GRAPHICAL_REQUEST']=$requestPath
$start.Environment['MODELRYX_NX_SAVED_VIEWS_ENABLED']='true'
$process=[Diagnostics.Process]::Start($start)
$stdout=$process.StandardOutput.ReadToEndAsync();$stderr=$process.StandardError.ReadToEndAsync()
$resultPath=Join-Path $workspace 'adapter/result.json'
try {
    $deadline=[DateTimeOffset]::UtcNow.AddSeconds(180)
    while(!(Test-Path $resultPath) -and !$process.HasExited -and [DateTimeOffset]::UtcNow -lt $deadline){Start-Sleep -Milliseconds 200;$process.Refresh()}
    if(!(Test-Path $resultPath)){throw "Graphical worker returned no atomic result: $workspace"}
    $result=Get-Content $resultPath -Raw|ConvertFrom-Json
    $bundle=@($result.outputs|Where-Object role -eq 'presentation-representations')
    if($bundle.Count -ne 1 -or $result.error){throw "Graphical export failed: $($result|ConvertTo-Json -Depth 8 -Compress)"}
    $archive=[IO.Compression.ZipFile]::OpenRead((Join-Path $workspace $bundle[0].relativePath))
    try {
        $reader=[IO.StreamReader]::new($archive.GetEntry('manifest.json').Open())
        try{$manifest=$reader.ReadToEnd()|ConvertFrom-Json}finally{$reader.Dispose()}
        $expectedViews=if($ExplodedAssembly){8}else{7}
        if(@($manifest.views).Count -ne $expectedViews -or @($manifest.failures).Count -ne 0){throw "Expected $expectedViews successful graphical views."}
        if($ExplodedAssembly -and @($manifest.views | Where-Object { $_.viewType -eq 'exploded' -and $_.viewName -eq 'Modelryx_Separated' }).Count -ne 1) {
            throw 'Expected the native exploded assembly view.'
        }
        foreach ($view in $manifest.views) {
            if ([string]$view.arrangement -cne $Arrangement -or [string]$view.referenceSet -cne $ReferenceSet) {
                throw 'Saved-view configuration evidence differs from the requested selection.'
            }
        }
    }finally{$archive.Dispose()}
    $snapshot=Get-Content -LiteralPath (Join-Path $workspace 'adapter/nx.snapshot.json') -Raw | ConvertFrom-Json
    if ($Arrangement -and $snapshot.active_arrangement -cne $Arrangement) { throw 'Snapshot arrangement differs from rendered configuration.' }
    if ($ReferenceSet -and $snapshot.active_reference_set -ine $ReferenceSet) { throw 'Snapshot reference set differs from rendered configuration.' }
    $selectionPath=Join-Path $fixture 'selection-fixture.json'
    if (Test-Path -LiteralPath $selectionPath) {
        $selection=Get-Content -LiteralPath $selectionPath -Raw | ConvertFrom-Json
        $suppressed=@($snapshot.occurrences | Where-Object name -eq $selection.suppressedOccurrence)
        $included=@($snapshot.occurrences | Where-Object name -eq $selection.includedOccurrence)
        if ($Arrangement -eq $selection.arrangement -and ($suppressed.Count -ne 1 -or !$suppressed[0].suppressed)) {
            throw 'Requested arrangement did not suppress its designated occurrence.'
        }
        if ($ReferenceSet -eq $selection.referenceSet -and ($included.Count -ne 1 -or
            $included[0].included_in_reference_set -ne $true -or $suppressed[0].included_in_reference_set -ne $false -or $snapshot.has_own_geometry)) {
            throw 'Requested reference set did not retain exactly its selected component geometry.'
        }
    }
    if ($ReferenceSet -ieq 'Empty' -and ($snapshot.has_own_geometry -or
        @($snapshot.occurrences | Where-Object included_in_reference_set -ne $false).Count -gt 0)) {
        throw 'Empty reference-set snapshot retained participating geometry.'
    }
    [IO.Compression.ZipFile]::ExtractToDirectory((Join-Path $workspace $bundle[0].relativePath),(Join-Path $workspace 'images'))
    foreach($path in $hashes.Keys){if((Get-FileHash -LiteralPath $path).Hash -ne $hashes[$path]){throw "Graphical export changed source bytes: $path"}}
    @{viewCount=$expectedViews; arrangement=$Arrangement; referenceSet=$ReferenceSet; sourceUnchanged=$true;
        nxVersion=$result.nxVersion; sourceHashes=$hashes} | ConvertTo-Json -Depth 8 |
        Set-Content -LiteralPath (Join-Path $workspace 'verified-graphical.json')
    "PASS: automatic NX graphical startup exported $expectedViews views with unchanged source files. Evidence: $workspace"
}finally{
    if(!$process.HasExited){$process.Kill($true);$process.WaitForExit()}
    [IO.File]::WriteAllText((Join-Path $workspace 'graphics.stdout.log'),$stdout.GetAwaiter().GetResult())
    [IO.File]::WriteAllText((Join-Path $workspace 'graphics.stderr.log'),$stderr.GetAwaiter().GetResult())
    $process.Dispose()
}
