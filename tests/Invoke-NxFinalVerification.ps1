param(
    [string]$NxDirectory = 'C:\Program Files\Siemens\NX2506',
    [string]$ResumeDirectory = '',
    [switch]$IncludeAssemblyGlb,
    [switch]$IncludeEnhancements,
    [string]$BuildConfiguration = 'Release',
    [string]$Dotnet = ''
)

# Opt-in, sequential licensed-host regression sweep. Build projects and generate fixtures first.
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$NxDirectory = [IO.Path]::GetFullPath($NxDirectory)
if (!$Dotnet) { $Dotnet = (Get-Command dotnet -CommandType Application).Source }
$smoke = Join-Path $PSScriptRoot 'Invoke-NxNativeApiSmoke.ps1'
$results = @()
$binaryHashes = @{}
foreach ($relative in @(
    "src/Modelryx.NX.Adapter/bin/$BuildConfiguration/net8.0/Modelryx.NX.Adapter.dll",
    "src/Modelryx.NX.Api/bin/$BuildConfiguration/net8.0/Modelryx.NX.Api.dll",
    "src/Modelryx.NX.Core/bin/$BuildConfiguration/net8.0/Modelryx.NX.Core.dll",
    "src/Modelryx.NX.Automation/bin/$BuildConfiguration/net8.0/Modelryx.NX.Automation.dll",
    "tests/Modelryx.NX.Tests/bin/$BuildConfiguration/net8.0/Modelryx.NX.Tests.dll",
    "tests/Modelryx.NX.ApiTests/bin/$BuildConfiguration/net8.0/Modelryx.NX.ApiTests.dll",
    'src/Modelryx.NX.Preprocessor/bin/Release/net8.0/Modelryx.NX.Preprocessor.dll'
)) {
    $binaryHashes[$relative] = (Get-FileHash -LiteralPath (Join-Path $repo $relative)).Hash
}
if ($ResumeDirectory) {
    $run = [IO.Path]::GetFullPath($ResumeDirectory)
    $artifacts = [IO.Path]::GetFullPath((Join-Path $repo 'artifacts')) + [IO.Path]::DirectorySeparatorChar
    if (!$run.StartsWith($artifacts, [StringComparison]::OrdinalIgnoreCase) -or
        [IO.Path]::GetFileName($run) -notmatch '^final-verification-[0-9a-f]{32}$' -or
        !(Test-Path -LiteralPath (Join-Path $run 'results.json'))) { throw 'Resume requires an existing generated verification directory.' }
    $contextPath = Join-Path $run 'verification-context.json'
    if (!(Test-Path -LiteralPath $contextPath)) { throw 'This older run lacks binary/configuration fingerprints; start a fresh sweep.' }
    $context = Get-Content -LiteralPath $contextPath -Raw | ConvertFrom-Json
    if ($context.buildConfiguration -ne $BuildConfiguration -or
        $context.nxDirectory -ne [IO.Path]::GetFullPath($NxDirectory) -or
        $context.includeAssemblyGlb -ne [bool]$IncludeAssemblyGlb -or
        $context.includeEnhancements -ne [bool]$IncludeEnhancements) {
        throw 'Verification configuration changed; start a fresh sweep.'
    }
    foreach ($name in $binaryHashes.Keys) {
        if ($context.binaryHashes.$name -ne $binaryHashes[$name]) { throw 'Verification binaries changed; start a fresh sweep.' }
    }
    foreach ($binary in @('Adapter','Api')) {
        $path = Join-Path $repo ("src\Modelryx.NX.$binary\bin\$BuildConfiguration\net8.0\Modelryx.NX.$binary.dll")
        if ((Get-Item -LiteralPath $path).LastWriteTimeUtc -gt (Get-Item -LiteralPath $run).CreationTimeUtc) {
            throw 'Production binaries changed since this run; start a fresh sweep.'
        }
    }
    foreach ($result in (Get-Content (Join-Path $run 'results.json') -Raw | ConvertFrom-Json)) {
        if ($result.exitCode -eq 0) { $results += $result }
    }
} else {
    $run = Join-Path $repo ('artifacts\final-verification-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $run | Out-Null
    @{
        buildConfiguration=$BuildConfiguration; nxDirectory=[IO.Path]::GetFullPath($NxDirectory);
        includeAssemblyGlb=[bool]$IncludeAssemblyGlb; includeEnhancements=[bool]$IncludeEnhancements;
        binaryHashes=$binaryHashes; startedAt=[DateTimeOffset]::UtcNow.ToString('o'); productionQualified=$false;
        requiredLicenseFeatures=@(($env:Worker__NativeLicenseFeatures -split ';') | Where-Object { $_ })
    } | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $run 'verification-context.json')
}
$cases = @(
    @{name='core'; file=$dotnet; arguments=@('run','-c',$BuildConfiguration,'--no-build','--project',(Join-Path $PSScriptRoot 'Modelryx.NX.Tests\Modelryx.NX.Tests.csproj'))},
    @{name='api'; file=$dotnet; arguments=@('run','-c',$BuildConfiguration,'--no-build','--project',(Join-Path $PSScriptRoot 'Modelryx.NX.ApiTests\Modelryx.NX.ApiTests.csproj'))}
)
$cases += @{name='UploadRepeats'; file='powershell.exe'; arguments=@('-NoProfile','-ExecutionPolicy','Bypass','-File',$smoke,'-NxDirectory',$NxDirectory,'-UploadRepeats','30')}
foreach ($mode in @('Extended','EdgeExportsOnly','CorpusOnly','AssemblyOnly','UnitsOnly','MultiBodyOnly','EdgeCasesOnly','DrawingOnly','TimeoutOnly','CrashRecovery','RoundTripOnly')) {
    $cases += @{name=$mode; file='powershell.exe'; arguments=@('-NoProfile','-ExecutionPolicy','Bypass','-File',$smoke,'-NxDirectory',$NxDirectory,('-' + $mode))}
}
$cases += @{name='StepRepeats'; file='powershell.exe'; arguments=@('-NoProfile','-ExecutionPolicy','Bypass','-File',$smoke,'-NxDirectory',$NxDirectory,'-StepRepeats','6')}
$cases += @{name='GracefulShutdown'; file=$dotnet; arguments=@('run','-c',$BuildConfiguration,'--no-build','--project',(Join-Path $PSScriptRoot 'Modelryx.NX.ApiTests\Modelryx.NX.ApiTests.csproj'),'--','--native-shutdown',$repo,$NxDirectory)}
if ($IncludeAssemblyGlb) {
    $cases += @{name='AssemblyGlb';file='powershell.exe';arguments=@('-NoProfile','-ExecutionPolicy','Bypass','-File',$smoke,'-NxDirectory',$NxDirectory,'-AssemblyGlbOnly')}
}
if ($IncludeEnhancements) {
    $cases += @{name='NativeEnhancements';file='powershell.exe';arguments=@('-NoProfile','-ExecutionPolicy','Bypass','-File',(Join-Path $PSScriptRoot 'Invoke-NxEnhancementSmoke.ps1'),'-NxDirectory',$NxDirectory,'-BuildConfiguration',$BuildConfiguration,'-Dotnet',$Dotnet)}
}
foreach ($case in $cases) {
    if ($case.file -eq 'powershell.exe' -and $case.arguments -contains $smoke) {
        $case.arguments += @('-BuildConfiguration', $BuildConfiguration, '-Dotnet', $Dotnet)
    }
    if ($results.name -contains $case.name) { Write-Output "Previously passed: $($case.name)"; continue }
    Write-Output "Running $($case.name)..."
    $timer = [Diagnostics.Stopwatch]::StartNew()
    $arguments = $case.arguments
    $ErrorActionPreference = 'Continue'
    Push-Location -LiteralPath $repo
    try {
        & $case.file @arguments 2>&1 | Tee-Object -FilePath (Join-Path $run ($case.name + '.log'))
        $code = $LASTEXITCODE
    } finally {
        Pop-Location
        $ErrorActionPreference = 'Stop'
    }
    $timer.Stop()
    $results += [pscustomobject]@{name=$case.name; exitCode=$code; elapsedSeconds=$timer.Elapsed.TotalSeconds}
    $results | ConvertTo-Json | Set-Content (Join-Path $run 'results.json')
    if ($code -ne 0) { throw "Verification failed: $($case.name). Evidence: $run" }
}
Write-Output "PASS: $($results.Count) suites. Evidence: $run"

