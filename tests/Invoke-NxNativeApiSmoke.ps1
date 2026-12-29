param(
    [string]$NxDirectory = 'C:\Program Files\Siemens\NX',
    [string]$Dotnet = '',
    [string]$BuildConfiguration = 'Release',
    [int]$Port = 5187,
    [switch]$TimeoutOnly,
    [switch]$Extended,
    [switch]$DrawingOnly,
    [switch]$DrawingPmiOnly,
    [string]$DrawingPmiFixtureDirectory = '',
    [switch]$UnitsOnly,
    [ValidateRange(0, 10)][int]$StepRepeats = 0,
    [switch]$CrashRecovery,
    [switch]$RoundTripOnly,
    [switch]$MultiBodyOnly,
    [switch]$EdgeCasesOnly,
    [switch]$DirectGlbOnly,
    [ValidateRange(1, 10)][int]$DirectGlbRepeats = 1,
    [switch]$CorpusOnly,
    [switch]$EdgeExportsOnly,
    [switch]$AssemblyOnly,
    [switch]$AssemblyGlbOnly,
    [string]$StepWorkerUrl = $env:StepWorker__ServiceUrl,
    [string]$StepWorkerApiKey = $env:StepWorker__ApiKey,
    [ValidateRange(0, 50)][int]$UploadRepeats = 0
)

# Opt-in licensed-host test. Run after Release builds of Adapter (managed_core) and API.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Net.Http
Add-Type -AssemblyName System.IO.Compression.FileSystem
Add-Type -AssemblyName System.IO.Compression
function Get-Sha256([string]$path) {
    $stream = [IO.File]::OpenRead($path)
    $algorithm = [Security.Cryptography.SHA256]::Create()
    try {
        $hash = $algorithm.ComputeHash($stream)
        return [pscustomobject]@{ Hash = (-join ($hash | ForEach-Object { $_.ToString('x2') })) }
    } finally {
        $algorithm.Dispose()
        $stream.Dispose()
    }
}
# NXBIN can shadow PowerShell module discovery after this script prepends it to PATH. Keep the
# existing hash call sites deterministic without relying on the Utility module being auto-loaded.
function Get-FileHash {
    param([string]$Path, [string]$LiteralPath)
    return Get-Sha256 $(if ($LiteralPath) { $LiteralPath } else { $Path })
}
if (@($TimeoutOnly, $Extended, $DrawingOnly, $DrawingPmiOnly, $UnitsOnly, ($StepRepeats -gt 0), $CrashRecovery, $RoundTripOnly, $MultiBodyOnly, $EdgeCasesOnly, $DirectGlbOnly, $CorpusOnly, $EdgeExportsOnly, $AssemblyOnly, $AssemblyGlbOnly, ($UploadRepeats -gt 0)).Where({ $_ }).Count -gt 1) { throw 'Select only one test mode.' }
if ($DrawingPmiOnly -and !$DrawingPmiFixtureDirectory) { throw 'DrawingPmiOnly requires DrawingPmiFixtureDirectory.' }
if ($AssemblyGlbOnly) {
    if ([string]::IsNullOrWhiteSpace($StepWorkerApiKey)) { $StepWorkerApiKey = $env:Modelryx_INTERNAL_WORKER_KEY }
    $serviceUri = $null
    if ([string]::IsNullOrWhiteSpace($StepWorkerUrl) -or
        ![Uri]::TryCreate($StepWorkerUrl, [UriKind]::Absolute, [ref]$serviceUri) -or
        $serviceUri.Scheme -notin @('http','https')) {
        throw 'AssemblyGlbOnly requires a running STEP worker: set StepWorker__ServiceUrl or pass -StepWorkerUrl.'
    }
    if ([string]::IsNullOrWhiteSpace($StepWorkerApiKey)) { throw 'AssemblyGlbOnly requires StepWorker__ApiKey or Modelryx_INTERNAL_WORKER_KEY.' }
    # Fail before starting NX or creating test storage when the external service is incompatible.
    $converterClient = New-Object System.Net.Http.HttpClient
    $converterClient.Timeout = [TimeSpan]::FromSeconds(15)
    $converterClient.DefaultRequestHeaders.Add('X-Modelryx-Worker-Key', $StepWorkerApiKey)
    try {
        $response = $converterClient.GetAsync($StepWorkerUrl.TrimEnd('/') + '/capabilities').GetAwaiter().GetResult()
        try {
            $null = $response.EnsureSuccessStatusCode()
            $converter = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json
            if ($converter.capabilities.component_bundle_to_glb -ne $true -or
                @($converter.capabilities.component_bundle_input_units) -notcontains 'millimeter') {
                throw 'STEP worker does not advertise millimeter component-bundle conversion.'
            }
        } finally { $response.Dispose() }
    } finally { $converterClient.Dispose() }
}
$repo = Split-Path $PSScriptRoot -Parent
if (!$Dotnet) { $Dotnet = (Get-Command dotnet -CommandType Application).Source }
$api = Join-Path $repo "src\Modelryx.NX.Api\bin\$BuildConfiguration\net8.0\Modelryx.NX.Api.dll"
$adapter = Join-Path $repo "src\Modelryx.NX.Adapter\bin\$BuildConfiguration\net8.0\Modelryx.NX.Adapter.exe"
$sample = Join-Path $NxDirectory 'UGOPEN\SampleNXOpenApplications\Java\Selection_UIStyler\Block.prt'
$env:MODELRYX_NXOPEN_DIR = Join-Path $NxDirectory 'NXBIN\managed_core'
$env:UGII_BASE_DIR = $NxDirectory
$env:PATH = (Join-Path $NxDirectory 'NXBIN') + ';' + $env:PATH
foreach ($path in @($Dotnet, $api, $adapter, $sample)) {
    if (!(Test-Path -LiteralPath $path)) { throw "Required file missing: $path" }
}
$run = Join-Path $repo ('artifacts\native-api-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $run | Out-Null
$source = Join-Path $run 'block.prt'
Copy-Item -LiteralPath $sample -Destination $source
$originalHash = (Get-Sha256 $source).Hash
$key = [guid]::NewGuid().ToString('N')
$base = "http://127.0.0.1:$Port"
$client = New-Object System.Net.Http.HttpClient
$client.Timeout = [TimeSpan]::FromSeconds(15)
$client.DefaultRequestHeaders.Add('X-Modelryx-Worker-Key', $key)
$process = $null
$orphanedProcesses = New-Object 'System.Collections.Generic.List[System.Diagnostics.Process]'
$apiLogCopies = New-Object 'System.Collections.Generic.List[object]'
$checks = New-Object 'System.Collections.Generic.List[string]'

function Assert($condition, [string]$message) {
    if (!$condition) { throw "Assertion failed: $message" }
}
function JsonRequest([string]$method, [string]$path) {
    $message = New-Object System.Net.Http.HttpRequestMessage ([System.Net.Http.HttpMethod]::new($method)), ($base + $path)
    try {
        $response = $client.SendAsync($message).GetAwaiter().GetResult()
        try {
            $body = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
            return @{ Code = [int]$response.StatusCode; Body = ($body | ConvertFrom-Json) }
        } finally { $response.Dispose() }
    } finally { $message.Dispose() }
}
function Submit([string]$path, [string[]]$required, [string[]]$preferred = @(), [string]$hash = '',
    [string]$rootPath = 'block.prt', [string]$documentKind = 'part') {
    if (!$hash) { $hash = (Get-Sha256 $path).Hash }
    $id = [guid]::NewGuid().ToString()
    $request = @{
        contractVersion = '1.0'; jobId = $id; attempt = 1; cadSystem = 'siemens_nx'; documentKind = $documentKind
        source = @{snapshotId = $id; sha256 = $hash; size = (Get-Item -LiteralPath $path).Length; rootPath = $rootPath}
        requiredOutputs = $required; preferredOutputs = $preferred; expiresAt = [DateTimeOffset]::UtcNow.AddMinutes(15).ToString('o')
    }
    $form = New-Object System.Net.Http.MultipartFormDataContent
    try {
        $requestContent = New-Object System.Net.Http.StringContent ($request | ConvertTo-Json -Depth 8)
        $form.Add($requestContent, 'request', 'request.json')
        $sourceContent = New-Object System.Net.Http.ByteArrayContent (,[IO.File]::ReadAllBytes($path))
        $form.Add($sourceContent, 'source', 'source.prt')
        $response = $client.PostAsync($base + '/api/v1/jobs', $form).GetAwaiter().GetResult()
        try { Assert ([int]$response.StatusCode -eq 202) ("submission HTTP " + [int]$response.StatusCode + ': ' + $response.Content.ReadAsStringAsync().GetAwaiter().GetResult()) }
        finally { $response.Dispose() }
    } finally { $form.Dispose() }
    return $id
}
function WaitJob([string]$id, [string[]]$states, [int]$seconds = 300) {
    $deadline = [DateTime]::UtcNow.AddSeconds($seconds)
    do {
        $response = JsonRequest 'GET' "/api/v1/jobs/$id"
        Assert ($response.Code -eq 200) 'job lookup'
        $job = $response.Body
        if ($states -contains $job.state) { return $job }
        if (@('Failed','Cancelled','Expired','Partial','ReadyToPublish') -contains $job.state) {
            throw "Unexpected terminal job: $($job | ConvertTo-Json -Depth 12)"
        }
        Start-Sleep -Milliseconds 500
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Timed out waiting for job $id"
}

function StartApi {
    $p = [Diagnostics.Process]::Start($start)
    foreach ($channel in @('stdout','stderr')) {
        $stream = [IO.File]::Open((Join-Path $run ("api-$($p.Id)-$channel.log")), [IO.FileMode]::Create, [IO.FileAccess]::Write, [IO.FileShare]::Read)
        $inputStream = if ($channel -eq 'stdout') { $p.StandardOutput.BaseStream } else { $p.StandardError.BaseStream }
        $apiLogCopies.Add(@{task=$inputStream.CopyToAsync($stream); stream=$stream})
    }
    return $p
}

function RestartApiOnly {
    # Deliberately simulate host failure without stopping its native child.
    $script:process.Kill()
    Assert ($script:process.WaitForExit(10000)) 'test API stopped'
    $script:process.Dispose()
    $script:process = StartApi
    $online = $false
    for ($i = 0; $i -lt 40; $i++) {
        if ($script:process.HasExited) { throw 'API exited during crash recovery startup.' }
        try { $online = (JsonRequest 'GET' '/health').Code -eq 200 } catch { }
        if ($online) { break }
        Start-Sleep -Milliseconds 250
    }
    Assert $online 'restarted API is online'
}

try {
    $start = New-Object System.Diagnostics.ProcessStartInfo
    $start.FileName = $Dotnet
    $start.Arguments = '"' + $api + '"'
    $start.WorkingDirectory = $run
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.EnvironmentVariables['ASPNETCORE_URLS'] = $base
    $start.EnvironmentVariables['Worker__ApiKey'] = $key
    $start.EnvironmentVariables['Worker__DataDirectory'] = Join-Path $run 'jobs'
    $start.EnvironmentVariables['Worker__AdapterExecutable'] = $adapter
    $start.EnvironmentVariables['Worker__ProcessingEnabled'] = 'true'
    $start.EnvironmentVariables['Worker__AllowUnqualifiedAdapter'] = 'true'
    $start.EnvironmentVariables['Worker__NativeProcessingQualified'] = 'false'
    $start.EnvironmentVariables['Worker__NativeGlbQualified'] = $(if ($DirectGlbOnly) { 'true' } else { 'false' })
    $start.EnvironmentVariables['Worker__AssemblyGlbEnabled'] = $(if ($AssemblyGlbOnly) { 'true' } else { 'false' })
    $start.EnvironmentVariables['Worker__DrawingProcessingEnabled'] = $DrawingPmiOnly.ToString()
    $start.EnvironmentVariables['Worker__DrawingPdfEnabled'] = $DrawingPmiOnly.ToString()
    if ($AssemblyGlbOnly) {
        $start.EnvironmentVariables['StepWorker__ServiceUrl'] = $StepWorkerUrl
        $start.EnvironmentVariables['StepWorker__ApiKey'] = $StepWorkerApiKey
    }
    $start.EnvironmentVariables['Worker__MaxAttempts'] = '1'
    if ($CrashRecovery) { $start.EnvironmentVariables['Worker__RetentionHours'] = '1' }
    $start.EnvironmentVariables['Worker__NativeTimeoutSeconds'] = $(if ($TimeoutOnly) { '1' } else { '240' })
    $start.EnvironmentVariables['MODELRYX_NXOPEN_DIR'] = Join-Path $NxDirectory 'NXBIN\managed_core'
    $start.EnvironmentVariables['MODELRYX_NX_NATIVE_ENABLED'] = 'true'
    $start.EnvironmentVariables['UGII_BASE_DIR'] = $NxDirectory
    $start.EnvironmentVariables['PATH'] = (Join-Path $NxDirectory 'NXBIN') + ';' + $env:PATH
    $process = StartApi
    $online = $false
    for ($i = 0; $i -lt 40; $i++) {
        if ($process.HasExited) { throw 'API exited during startup; check console diagnostics.' }
        try { $online = (JsonRequest 'GET' '/health').Code -eq 200 } catch { }
        if ($online) { break }
        Start-Sleep -Milliseconds 250
    }
    Assert $online 'isolated API started'
    $anonymous = New-Object System.Net.Http.HttpClient
    try {
        $response = $anonymous.GetAsync($base + '/api/v1/jobs').GetAwaiter().GetResult()
        try { Assert ([int]$response.StatusCode -eq 401) 'protected routes reject missing API key' }
        finally { $response.Dispose() }
    } finally { $anonymous.Dispose() }
    $checks.Add('Protected routes reject requests without the API key')
    Assert ((JsonRequest 'GET' '/ready').Code -eq 503) 'unqualified host remains not ready'
    $checks.Add('Readiness remains 503 in development mode')
    $capabilities = (JsonRequest 'GET' '/api/v1/capabilities').Body
    Assert (@($capabilities.documentKinds).Count -eq 0 -and @($capabilities.capabilities).Count -eq 0) 'unqualified host does not advertise production capabilities'
    Assert ($capabilities.development.enabled -and @($capabilities.development.documentKinds) -contains 'assembly' -and
        @($capabilities.development.capabilities) -contains 'assembly-occurrences-v1') 'development capability disclosure includes assembly evidence only'
    $checks.Add('Development-only assembly capability is explicit while production capabilities and readiness remain unavailable')

    if ($DrawingPmiOnly) {
        Assert (@($capabilities.development.documentKinds) -contains 'drawing' -and
            @($capabilities.development.capabilities) -contains 'drawing-metadata-v1') 'drawing capability requires explicit development enablement'
        $fixture = [IO.Path]::GetFullPath($DrawingPmiFixtureDirectory)
        $artifactRoot = [IO.Path]::GetFullPath((Join-Path $repo 'artifacts')) + [IO.Path]::DirectorySeparatorChar
        Assert ($fixture.StartsWith($artifactRoot, [StringComparison]::OrdinalIgnoreCase)) 'drawing test sources must be generated artifact fixtures'
        $expected = Get-Content -LiteralPath (Join-Path $fixture 'expected.json') -Raw | ConvertFrom-Json
        Assert ($expected.provenance -eq 'Generated drawing/PMI qualification geometry; no user CAD inputs') 'synthetic drawing fixture provenance'
        foreach ($document in $expected.documents) {
            Assert ([IO.Path]::GetFileName($document.filename) -eq $document.filename) 'drawing fixture has a safe basename'
            $path = Join-Path $fixture $document.filename
            $hash = (Get-FileHash -LiteralPath $path).Hash
            $id = Submit $path @('native-snapshot','part-metadata','model-preview','drawing-pdf') @() '' $document.filename 'drawing'
            $job = WaitJob $id @('Partial','ReadyToPublish')
            $job | ConvertTo-Json -Depth 25 | Set-Content -LiteralPath (Join-Path $run ($id + '.drawing-job.json'))
            foreach($role in @('native-snapshot','part-metadata','model-preview','drawing-pdf')) {
                $output = @($job.result.outputs | Where-Object role -eq $role)
                Assert ($output.Count -eq 1) "Drawing output $role is published"
                $bytes = $client.GetByteArrayAsync($base + $output[0].downloadUrl).GetAwaiter().GetResult()
                $download = Join-Path $run ($id + '.' + $role)
                [IO.File]::WriteAllBytes($download, $bytes)
                Assert ($bytes.Length -eq $output[0].size -and (Get-FileHash -LiteralPath $download).Hash -eq $output[0].sha256) 'drawing authenticated output hash and size'
            }
            $snapshot = (JsonRequest 'GET' "/api/v1/jobs/$id/outputs/native-snapshot").Body
            $metadata = (JsonRequest 'GET' "/api/v1/jobs/$id/outputs/part-metadata").Body
            Assert ($snapshot.document_type -eq 'drawing' -and @($snapshot.drawing_sheets).Count -eq 2 -and
                @($snapshot.pmi).Count -eq $(if ($document.pmi_count) { $document.pmi_count } else { 3 })) 'API retains native drawing and semantic PMI inventory'
            Assert ($metadata.identity.kind -eq 'drawing' -and $metadata.drawings[0].page_count -eq 2 -and
                @($metadata.drawings[0].entities).Count -ge 14) 'normalized drawing contract retains sheet annotations'
            Assert ((Get-FileHash -LiteralPath $path).Hash -eq $hash) 'API drawing extraction does not modify its source'
        }
        $checks.Add('Metric/inch drawing metadata and PDFs publish through authenticated API with verified hashes, semantic PMI and unchanged sources')
    } elseif ($UploadRepeats -gt 0) {
        for ($iteration = 1; $iteration -le $UploadRepeats; $iteration++) {
            # Hash rejection exercises upload/storage while avoiding NX startup entirely.
            $id = Submit $source @('native-snapshot') @() ('0' * 64)
            $job = WaitJob $id @('Failed')
            Assert ($job.error.code -eq 'NX_SOURCE_INVALID') 'upload accepted and intentionally rejected before NX'
            Write-Output "Upload/storage repetition $iteration/$UploadRepeats verified."
        }
        $checks.Add("$UploadRepeats sequential uploads accepted and stored; intentional hash rejection before NX")
    } elseif ($CorpusOnly) {
        $samples = @(
            'Java\parts\toycar_wheel.prt',
            'Java\parts\toycar_body.prt',
            'Java\parts\toycar_axle.prt',
            'DotNet\BlockStyler\HoleCoordinates\HoleCoordinates.prt',
            'DotNet\LayerOrganize\layer_organize_test_part.prt'
        )
        $nativeEvidenceCounts = @{
            'Java\parts\toycar_wheel.prt' = @(2, 7, 3)
            'Java\parts\toycar_body.prt' = @(2, 8, 7)
            'Java\parts\toycar_axle.prt' = @(2, 2, 1)
            'DotNet\BlockStyler\HoleCoordinates\HoleCoordinates.prt' = @(2, 28, 8)
        }
        $results = @()
        foreach ($relative in $samples) {
            $samplePath = Join-Path $NxDirectory ('UGOPEN\SampleNXOpenApplications\' + $relative)
            $sampleHash = (Get-FileHash -LiteralPath $samplePath).Hash
            $timer = [Diagnostics.Stopwatch]::StartNew()
            $id = Submit $samplePath @('native-snapshot','part-metadata','step') @() '' ([IO.Path]::GetFileName($samplePath))
            $job = WaitJob $id @('Failed','Partial','ReadyToPublish')
            $timer.Stop()
            $step = @($job.result.outputs | Where-Object role -eq 'step')
            # This vendor layer sample contains drawing sheets as well as modeling data.
            $expectedDrawingRejection = $relative -eq 'DotNet\LayerOrganize\layer_organize_test_part.prt'
            $systemVersion = $null
            $nxOpenVersion = $null
            $licenseStatus = $null
            $attributeCount = $null
            $expressionCount = $null
            $featureCount = $null
            $expectedOutcome = if ($expectedDrawingRejection) {
                $job.state -eq 'Failed' -and $job.error.code -eq 'NX_EXTRACTION_FAILED' -and $job.error.message -match 'drawing sheets'
            } else {
                $snapshot = (JsonRequest 'GET' "/api/v1/jobs/$id/outputs/native-snapshot").Body
                $systemVersion = [string]$snapshot.system_version
                $nxOpenVersion = [string]$snapshot.nx_open_version
                $licenseStatus = [string]$snapshot.license.status
                $attributes = @($snapshot.typed_attributes)
                $expressions = @($snapshot.expressions)
                $features = @($snapshot.features)
                $attributeCount = $attributes.Count
                $expressionCount = $expressions.Count
                $featureCount = $features.Count
                $expectedEvidence = $nativeEvidenceCounts[$relative]
                $step.Count -eq 1 -and ![string]::IsNullOrWhiteSpace($systemVersion) -and ![string]::IsNullOrWhiteSpace($nxOpenVersion) -and ![string]::IsNullOrWhiteSpace($licenseStatus) -and
                    $attributeCount -eq $expectedEvidence[0] -and $expressionCount -eq $expectedEvidence[1] -and $featureCount -eq $expectedEvidence[2] -and
                    @($attributes | Where-Object { [string]::IsNullOrWhiteSpace([string]$_.title) -or [string]::IsNullOrWhiteSpace([string]$_.value_type) }).Count -eq 0 -and
                    @($expressions | Where-Object { [string]::IsNullOrWhiteSpace([string]$_.name) }).Count -eq 0 -and
                    @($features | Where-Object { [string]::IsNullOrWhiteSpace([string]$_.id) -or [string]::IsNullOrWhiteSpace([string]$_.type) }).Count -eq 0
            }
            $results += [pscustomobject]@{sample=$relative; jobId=$id; state=$job.state; error=$job.error; stepPresent=($step.Count -eq 1); systemVersion=$systemVersion; nxOpenVersion=$nxOpenVersion; licenseStatus=$licenseStatus; typedAttributeCount=$attributeCount; expressionCount=$expressionCount; featureCount=$featureCount; expectedDrawingRejection=$expectedDrawingRejection; passed=$expectedOutcome; elapsedSeconds=$timer.Elapsed.TotalSeconds}
            $results | ConvertTo-Json -Depth 12 | Set-Content (Join-Path $run 'corpus-results.json')
            $job | ConvertTo-Json -Depth 20 | Set-Content (Join-Path $run ($id + '.job.json'))
            Write-Output "Corpus $relative : $($job.state) $($job.error.message)"
            if ($step.Count -eq 1) {
                foreach ($output in $job.result.outputs) {
                    $bytes = $client.GetByteArrayAsync($base + $output.downloadUrl).GetAwaiter().GetResult()
                    $download = Join-Path $run ($id + '.' + $output.role)
                    [IO.File]::WriteAllBytes($download, $bytes)
                    Assert ($bytes.Length -eq $output.size -and (Get-FileHash $download).Hash.ToLowerInvariant() -eq $output.sha256) 'corpus output hash and size'
                }
            }
            Assert ((Get-FileHash -LiteralPath $samplePath).Hash -eq $sampleHash) 'installed corpus sample unchanged'
        }
        Assert (@($results | Where-Object { !$_.passed }).Count -eq 0) "installed corpus outcomes match supported document scope; see $run\corpus-results.json"
        $checks.Add('Four vendor modeling samples exported STEP with verified hashes and NX release evidence; mixed drawing/model sample explicitly rejected; all sources unchanged')
    } elseif ($AssemblyGlbOnly) {
        $samples = Join-Path $NxDirectory 'UGOPEN\SampleNXOpenApplications\Java\parts'
        $sourceHashes = @{}
        foreach ($name in @('toycar_assy.prt','toycar_axle_assy.prt','toycar_axle.prt','toycar_body.prt','toycar_wheel.prt')) {
            $sourceHashes[$name] = (Get-Sha256 (Join-Path $samples $name)).Hash
        }
        $preprocessor = Join-Path $repo 'src\Modelryx.NX.Preprocessor\bin\Release\net8.0\Modelryx.NX.Preprocessor.dll'
        $assemblyZip = Join-Path $run 'toycar-assembly.zip'
        $packageText = (& $Dotnet $preprocessor (Join-Path $samples 'toycar_assy.prt') $assemblyZip --discover-references) -join "`n"
        Assert ($LASTEXITCODE -eq 0) 'native assembly package discovery succeeded'
        [IO.File]::WriteAllText((Join-Path $run 'assembly-package-build.json'), $packageText)
        $package = $packageText | ConvertFrom-Json
        $id = Submit $assemblyZip @('native-snapshot','part-metadata','model-preview','glb') @() '' $package.root_logical_path 'assembly'
        $job = WaitJob $id @('Partial','ReadyToPublish') 1000
        $job | ConvertTo-Json -Depth 25 | Set-Content (Join-Path $run 'assembly-glb-job.json')
        foreach ($role in @('native-snapshot','part-metadata','model-preview','glb')) {
            $output = @($job.result.outputs | Where-Object role -eq $role)
            Assert ($output.Count -eq 1) "assembly output $role exists"
            $bytes = $client.GetByteArrayAsync($base + $output[0].downloadUrl).GetAwaiter().GetResult()
            $filename = switch ($role) { 'glb' { 'model.glb' } 'model-preview' { 'model-preview.json' } default { "$role.json" } }
            $download = Join-Path $run $filename
            [IO.File]::WriteAllBytes($download, $bytes)
            Assert ($bytes.Length -eq $output[0].size -and (Get-Sha256 $download).Hash -eq $output[0].sha256) "assembly $role download hash and size"
        }
        $glb = @($job.result.outputs | Where-Object role -eq 'glb')[0]
        Assert ($glb.provenance.source_role -eq 'component-bundle' -and
            $glb.provenance.conversion -eq 'component-step-to-glb') 'GLB retains component STEP conversion provenance'
        Assert (@($job.result.outputs | Where-Object role -eq 'component-bundle').Count -eq 0) 'bundle is not a public result'
        Assert ((JsonRequest 'GET' "/api/v1/jobs/$id/outputs/component-bundle").Code -eq 404) 'internal bundle cannot be downloaded through public output route'
        $jobDirectory = Join-Path $run ('jobs\' + ([guid]$id).ToString('N'))
        $workspace = Join-Path $jobDirectory 'workspace'
        $bundle = Join-Path $jobDirectory 'output\component-geometry.zip'
        $archive = [IO.Compression.ZipFile]::OpenRead($bundle)
        try {
            $reader = New-Object IO.StreamReader ($archive.GetEntry('manifest.json').Open())
            try { $manifest = $reader.ReadToEnd() | ConvertFrom-Json } finally { $reader.Dispose() }
        } finally { $archive.Dispose() }
        Assert ($manifest.geometryUnits -eq 'millimeter' -and @($manifest.components).Count -eq 8) 'eight millimeter placements were exported'
        Assert (@($manifest.components.file | Select-Object -Unique).Count -eq 3) 'repeated placements share three prototype STEP files'
        $preview = Get-Content -LiteralPath (Join-Path $run 'model-preview.json') -Raw | ConvertFrom-Json
        $snapshot = Get-Content -LiteralPath (Join-Path $run 'native-snapshot.json') -Raw | ConvertFrom-Json
        foreach ($component in $manifest.components) {
            $native = @($snapshot.occurrences | Where-Object id -eq $component.occurrenceId)
            $bound = @($preview.items | Where-Object occurrenceId -eq $component.occurrenceId)
            Assert ($native.Count -eq 1 -and $native[0].prototype_id -eq $component.partId) 'exported identity matches native occurrence evidence'
            Assert ($bound.Count -eq 1 -and $bound[0].partId -eq $component.partId -and
                @($bound[0].renderOccurrenceIds) -contains $component.occurrenceId) 'every exported placement has its own validated binding'
        }
        [IO.File]::WriteAllText((Join-Path $run 'components.json'), ($manifest | ConvertTo-Json -Depth 15))
        foreach ($name in $sourceHashes.Keys) {
            Assert ((Get-Sha256 (Join-Path $samples $name)).Hash -eq $sourceHashes[$name]) 'installed assembly and dependencies unchanged'
        }
        foreach ($file in $package.files) {
            Assert ((Get-Sha256 (Join-Path $workspace ('source/' + $file.logicalPath))).Hash -eq $file.sha256) 'reconstructed native sources unchanged'
        }
        $checks.Add('Real native assembly bundle converted by the configured STEP service; public GLB hashes, provenance and eight exact bindings verified')
    } elseif ($AssemblyOnly) {
        $assembly = Join-Path $NxDirectory 'UGOPEN\SampleNXOpenApplications\Java\parts\toycar_assy.prt'
        $assemblyHash = (Get-Sha256 $assembly).Hash
        $preprocessor = Join-Path $repo 'src\Modelryx.NX.Preprocessor\bin\Release\net8.0\Modelryx.NX.Preprocessor.dll'
        $assemblyZip = Join-Path $run 'toycar-assembly.zip'
        & $Dotnet $preprocessor $assembly $assemblyZip --discover-references | Set-Content (Join-Path $run 'assembly-package-build.json')
        Assert ($LASTEXITCODE -eq 0) 'NXOpen discovery builds the assembly package'
        $id = Submit $assemblyZip @('native-snapshot','part-metadata','model-preview') @() '' 'toycar_assy.prt' 'assembly'
        $job = WaitJob $id @('Partial','ReadyToPublish')
        $job | ConvertTo-Json -Depth 20 | Set-Content (Join-Path $run 'assembly-job.json')
        foreach ($role in @('native-snapshot','part-metadata','model-preview')) {
            $output = @($job.result.outputs | Where-Object role -eq $role)
            Assert ($output.Count -eq 1) "assembly output $role exists"
            $bytes = $client.GetByteArrayAsync($base + $output[0].downloadUrl).GetAwaiter().GetResult()
            $download = Join-Path $run ('assembly-' + $role + '.download')
            [IO.File]::WriteAllBytes($download, $bytes)
            Assert ($bytes.Length -eq $output[0].size -and (Get-Sha256 $download).Hash -eq $output[0].sha256) "assembly $role download hash"
        }
        $snapshot = (JsonRequest 'GET' "/api/v1/jobs/$id/outputs/native-snapshot").Body
        Assert ($snapshot.document_type -eq 'assembly' -and @($snapshot.occurrences).Count -ge 8) 'assembly snapshot preserves occurrences'
        Assert (@($snapshot.occurrences | Where-Object { $null -eq $_.sibling_order -or $_.sibling_order -lt 0 }).Count -eq 0) 'assembly snapshot retains non-negative native sibling order for every occurrence'
        Assert ($snapshot.work_part -notmatch '^[A-Za-z]:[/\\]' -and $snapshot.display_part -notmatch '^[A-Za-z]:[/\\]' -and
            $snapshot.work_part -notmatch '(^|/)(\.\.?)(/|$)' -and $snapshot.display_part -notmatch '(^|/)(\.\.?)(/|$)') 'assembly work and display parts are workspace-relative evidence'
        Assert (@($snapshot.occurrences | Where-Object { $_.document_kind -eq 'subassembly' }).Count -ge 2) 'nested subassemblies remain explicit'
        Assert (@($snapshot.occurrences | Where-Object { $_.load_state -ne 'loaded' -or $_.prototype_path -match '(^|/)(\.\.?)(/|$)' }).Count -eq 0) 'assembly prototypes are loaded and workspace-relative'
        $repeatedPrototypeGroups = @($snapshot.occurrences | Group-Object prototype_id | Where-Object Count -gt 1)
        Assert ($repeatedPrototypeGroups.Count -gt 0 -and @($repeatedPrototypeGroups | ForEach-Object { $_.Group.id } | Select-Object -Unique).Count -gt 1 -and
            @($repeatedPrototypeGroups | ForEach-Object { $_.Group.prototype_path } | Select-Object -Unique).Count -lt @($repeatedPrototypeGroups | ForEach-Object { $_.Group }).Count) 'repeated occurrences retain distinct placement IDs while sharing native prototype identity and path'
        $metadata = (JsonRequest 'GET' "/api/v1/jobs/$id/outputs/part-metadata").Body
        Assert ($metadata.identity.kind -eq 'assembly' -and @($metadata.assembly.components).Count -ge 8) 'normalized assembly metadata retains occurrences'
        Assert (@($metadata.assembly.definitions).Count -lt @($metadata.assembly.components).Count -and
            @($metadata.assembly.components.id | Select-Object -Unique).Count -eq @($metadata.assembly.components).Count) 'repeated placements share a definition without losing occurrence IDs'
        Assert (@($metadata.configurations | Where-Object { $_.kind -eq 'reference_set' -and $_.active }).Count -eq 1) 'assembly metadata retains active native reference set'
        Assert (@($metadata.assembly.components | Where-Object { $_.definition_id -and $_.reference_set -eq 'MODEL' -and $_.visible }).Count -ge 8) 'normalized components retain native prototype and display context'
        Assert (@($metadata.assembly.components | Where-Object { $null -eq $_.order -or $_.order -lt 0 }).Count -eq 0) 'normalized components retain explicit native sibling order'
        Assert (@($metadata.assembly.components | Where-Object { $null -eq $_.reference -and $null -eq $_.substitute -and $null -eq $_.bom.structure }).Count -ge 8) 'unqueryable NX reference and substitute modes remain unavailable rather than guessed'
        Assert ($metadata.quality.sections.assembly.status -eq 'partial' -and @($metadata.quality.warnings | Where-Object { $_.text -like 'Reference-only or substitute mode was unavailable*' }).Count -eq 1) 'unavailable component modes make assembly evidence partial'
        Assert (@($metadata.assembly.components | Where-Object { $_.representation -in @('Exact','Lightweight','Partial','None') }).Count -ge 8) 'normalized components retain native representation mode'
        Assert (@($snapshot.occurrences | Where-Object { $null -ne $_.typed_attributes }).Count -ge 8) 'assembly occurrences retain a typed-attribute evidence collection'

        # Remove only a disposable package member and declare the original reference as unresolved.
        # The installed Siemens assembly and its dependency tree are never altered.
        $missingPackage = Join-Path $run 'toycar-assembly-missing-body.zip'
        Copy-Item -LiteralPath $assemblyZip -Destination $missingPackage
        $packageArchive = [IO.Compression.ZipFile]::Open($missingPackage, [IO.Compression.ZipArchiveMode]::Update)
        try {
            $manifestEntry = $packageArchive.GetEntry('Modelryx-nx-package.json')
            Assert ($null -ne $manifestEntry) 'assembly package manifest exists for missing-reference fixture'
            $manifestReader = New-Object IO.StreamReader ($manifestEntry.Open())
            try { $missingManifest = $manifestReader.ReadToEnd() | ConvertFrom-Json } finally { $manifestReader.Dispose() }
            $bodyEntry = $packageArchive.GetEntry('toycar_body.prt')
            Assert ($null -ne $bodyEntry) 'assembly package contains disposable body dependency'
            $bodyEntry.Delete()
            $manifestEntry.Delete()
            $missingManifest.files = @($missingManifest.files | Where-Object { $_.logicalPath -ne 'toycar_body.prt' })
            $missingManifest.references = @($missingManifest.references | Where-Object { $_.childLogicalPath -ne 'toycar_body.prt' })
            $missingManifest.missingReferences = @([pscustomobject]@{ reference = 'toycar_body.prt'; referencedBy = 'toycar_assy.prt' })
            $manifestWriter = New-Object IO.StreamWriter ($packageArchive.CreateEntry('Modelryx-nx-package.json').Open())
            try { $manifestWriter.Write(($missingManifest | ConvertTo-Json -Depth 20)) } finally { $manifestWriter.Dispose() }
        } finally { $packageArchive.Dispose() }
        $missingId = Submit $missingPackage @('native-snapshot','part-metadata') @() '' 'toycar_assy.prt' 'assembly'
        $null = WaitJob $missingId @('Partial')
        $missingSnapshot = (JsonRequest 'GET' "/api/v1/jobs/$missingId/outputs/native-snapshot").Body
        Assert (@($missingSnapshot.occurrences | Where-Object { $_.load_state -in @('missing','unresolved') }).Count -ge 1) 'missing package dependency remains an NX occurrence'
        Assert (@($missingSnapshot.occurrences | Where-Object {
            $_.load_state -in @('missing','unresolved') -and $null -eq $_.prototype_path -and
            $_.prototype_id -like 'unresolved:*' -and @($_.transform).Count -eq 16 -and $_.sibling_order -ge 0 -and
            $_.load_diagnostic -eq 'Prototype was not readable in the reconstructed package workspace.'
        }).Count -ge 1) 'missing occurrence retains unresolved identity, transform, and sibling-order evidence'
        Assert (@($missingSnapshot.warnings | Where-Object { $_ -like "NX could not load 'toycar_body.prt'*part left unloaded" }).Count -eq 1) 'native unloaded-component warning is preserved'
        $missingMetadata = (JsonRequest 'GET' "/api/v1/jobs/$missingId/outputs/part-metadata").Body
        Assert ($missingMetadata.quality.sections.assembly.status -eq 'partial' -and @($missingMetadata.quality.warnings | Where-Object {
            $_.text -like '*unresolved or unloaded prototype*'
        }).Count -ge 1) 'missing occurrence keeps normalized assembly quality partial'
        $missingDefinitions = @($missingMetadata.assembly.definitions | Where-Object { $_.status -in @('missing','unresolved') }).id
        Assert (@($missingMetadata.assembly.components | Where-Object {
            $_.definition_id -in $missingDefinitions -and $_.load_diagnostic -eq 'Prototype was not readable in the reconstructed package workspace.'
        }).Count -ge 1) 'normalized missing component retains scoped load diagnostic'
        $checks.Add('Declared missing package dependency remains visible as partial NX occurrence evidence')

        $attributeWorkspace = Join-Path $run 'assembly-attribute-workspace'
        [IO.Compression.ZipFile]::ExtractToDirectory($assemblyZip, $attributeWorkspace)
        $attributeRoot = Join-Path $attributeWorkspace 'toycar_assy.prt'
        $env:MODELRYX_NX_ASSEMBLY_ATTRIBUTE_ROOT = $attributeRoot
        & (Join-Path $NxDirectory 'NXBIN\run_journal.exe') (Join-Path $PSScriptRoot 'set_native_assembly_occurrence_attribute.py') |
            Set-Content (Join-Path $run 'assembly-occurrence-attribute.log')
        Assert ($LASTEXITCODE -eq 0) 'disposable assembly occurrence attribute fixture created'
        $attributeZip = Join-Path $run 'toycar-assembly-with-occurrence-attribute.zip'
        & $Dotnet $preprocessor $attributeRoot $attributeZip --discover-references |
            Set-Content (Join-Path $run 'assembly-attribute-package-build.json')
        Assert ($LASTEXITCODE -eq 0) 'NXOpen discovery packages disposable attribute fixture'
        $attributeId = Submit $attributeZip @('native-snapshot','part-metadata') @() '' 'toycar_assy.prt' 'assembly'
        $null = WaitJob $attributeId @('Partial','ReadyToPublish')
        $attributeMetadata = (JsonRequest 'GET' "/api/v1/jobs/$attributeId/outputs/part-metadata").Body
        $attributeSnapshot = (JsonRequest 'GET' "/api/v1/jobs/$attributeId/outputs/native-snapshot").Body
        Assert ($attributeMetadata.properties.Modelryx_ASSEMBLY_NOTE -eq 'fixture-root-only' -and
            $null -eq $attributeMetadata.properties.Modelryx_OCCURRENCE_NOTE) 'native root assembly attribute remains document-scoped evidence'
        Assert (@($attributeSnapshot.occurrences | Where-Object {
            @($_.typed_attributes | Where-Object { $_.title -eq 'Modelryx_OCCURRENCE_NOTE' -and $_.string_value -eq 'fixture-placement-only' }).Count -eq 1
        }).Count -eq 1) 'native occurrence attribute remains scoped to the marked placement'
        Assert ((Get-Sha256 $assembly).Hash -eq $assemblyHash) 'installed assembly source unchanged'
        $checks.Add('NXOpen discovery and API assembly extraction preserve loaded nested occurrences and normalized component reference evidence')
    } elseif ($EdgeExportsOnly) {
        $sheet = Join-Path $repo 'artifacts\edge-fixtures\sheet-part.prt'
        $empty = Join-Path $repo 'artifacts\edge-fixtures\empty-part.prt'
        $sheetHash = (Get-FileHash $sheet).Hash
        $emptyHash = (Get-FileHash $empty).Hash
        $id = Submit $sheet @('native-snapshot','step') @() '' 'sheet-part.prt'
        $job = WaitJob $id @('Partial','ReadyToPublish')
        Assert (@($job.result.outputs | Where-Object role -eq 'step').Count -eq 1) 'sheet STEP export available'
        $job | ConvertTo-Json -Depth 20 | Set-Content (Join-Path $run 'sheet-export-job.json')
        $id = Submit $empty @('native-snapshot') @('step') '' 'empty-part.prt'
        $job = WaitJob $id @('Partial')
        $job | ConvertTo-Json -Depth 20 | Set-Content (Join-Path $run 'empty-export-job.json')
        Assert (@($job.result.outputs | Where-Object role -eq 'step').Count -eq 0) 'empty geometry does not claim a usable STEP'
        Assert (@($job.result.outputs | Where-Object role -eq 'native-snapshot').Count -eq 1) 'empty export failure retains snapshot'
        Assert (($job.result.warnings -join ' ') -match 'requires at least one solid or sheet body') 'optional empty export reports native geometry limitation'
        $id = Submit $empty @('native-snapshot','step') @() '' 'empty-part.prt'
        $job = WaitJob $id @('Failed')
        $job | ConvertTo-Json -Depth 20 | Set-Content (Join-Path $run 'required-empty-export-job.json')
        Assert ($job.error.code -eq 'NX_OUTPUT_INVALID' -and $job.error.message -match 'NX_STEP_EXPORT_FAILED') 'required empty STEP fails with preserved adapter diagnostic'
        Assert ((JsonRequest 'GET' "/api/v1/jobs/$id/outputs/step").Code -eq 404) 'failed required empty export exposes no STEP'
        Assert ((Get-FileHash $sheet).Hash -eq $sheetHash -and (Get-FileHash $empty).Hash -eq $emptyHash) 'edge export inputs unchanged'
        $checks.Add('Sheet STEP export succeeds; empty part preserves native evidence without claiming a usable STEP')
    } elseif ($DirectGlbOnly) {
        # Keep STEP required so an unavailable nx_xr feature is a truthful Partial result, not a
        # destructive failed probe. Direct GLB remains preferred until this host is qualified.
        $glbResults = @()
        for ($iteration = 1; $iteration -le $DirectGlbRepeats; $iteration++) {
        $id = Submit $source @('native-snapshot','step') @('glb')
        $job = WaitJob $id @('Partial','ReadyToPublish')
        $job | ConvertTo-Json -Depth 20 | Set-Content (Join-Path $run 'direct-glb-job.json')
        $job | ConvertTo-Json -Depth 20 | Set-Content (Join-Path $run ("direct-glb-job-$iteration.json"))
        $step = @($job.result.outputs | Where-Object role -eq 'step')
        $glb = @($job.result.outputs | Where-Object role -eq 'glb')
        Assert ($step.Count -eq 1) 'direct GLB probe retains a validated native STEP fallback'
        if ($glb.Count -eq 1) {
            $bytes = $client.GetByteArrayAsync($base + $glb[0].downloadUrl).GetAwaiter().GetResult()
            $glbPath = Join-Path $run ("model-$iteration.glb")
            [IO.File]::WriteAllBytes($glbPath, $bytes)
            Assert ($bytes.Length -ge 12 -and [BitConverter]::ToUInt32($bytes, 0) -eq 0x46546C67) 'direct GLB has a valid binary glTF header'
            Assert ([BitConverter]::ToUInt32($bytes, 4) -eq 2 -and [BitConverter]::ToUInt32($bytes, 8) -eq $bytes.Length) 'direct GLB version and declared length match download'
            $downloadHash = (Get-Sha256 $glbPath).Hash
            Assert ($bytes.Length -eq $glb[0].size -and $downloadHash -eq $glb[0].sha256) 'direct GLB download matches manifest size and hash'
            Assert ($glb[0].provenance.source_role -eq 'authoritative-native' -and
                $glb[0].provenance.generator -eq 'siemens-nxopen-extended-reality' -and
                $glb[0].provenance.license_feature -eq 'nx_xr') 'direct GLB carries native provenance and feature evidence'
            $checks.Add('NX direct GLB probe succeeded; output and nx_xr provenance were validated')
            $glbResults += [pscustomobject]@{iteration=$iteration; jobId=$id; directGlb=$true; sha256=$downloadHash; size=$bytes.Length; stepPresent=$true}
        } else {
            Assert ($job.state -eq 'Partial' -and @($job.result.warnings | Where-Object { $_ -match 'glb|GLB' }).Count -gt 0) 'unavailable direct GLB remains a partial result with a diagnostic'
            $checks.Add('NX direct GLB probe was unavailable; validated native STEP fallback remains available')
            $glbResults += [pscustomobject]@{iteration=$iteration; jobId=$id; directGlb=$false; sha256=$null; size=$null; stepPresent=$true}
        }
        $glbResults | ConvertTo-Json -Depth 8 | Set-Content (Join-Path $run 'direct-glb-repetitions.json')
        Write-Output "Direct GLB probe $iteration/$DirectGlbRepeats completed: direct=$($glb.Count -eq 1)."
        }
        if ($DirectGlbRepeats -gt 1) {
            $available = @($glbResults | Where-Object directGlb)
            if ($available.Count -eq $DirectGlbRepeats) {
                Assert (@($available.sha256 | Select-Object -Unique).Count -eq 1) 'repeated direct GLB exports are byte-identical for the pinned fixture'
                $checks.Add("$DirectGlbRepeats sequential NX GLB exports are byte-identical with verified download hashes")
            } else {
                Assert ($available.Count -eq 0) 'direct GLB availability is consistent across repeated jobs'
            }
        }
    } elseif ($EdgeCasesOnly) {
        foreach ($fixture in @('empty-part.prt', 'sheet-part.prt')) {
            $fixturePath = Join-Path $repo ('artifacts\edge-fixtures\' + $fixture)
            $fixtureHash = (Get-FileHash -LiteralPath $fixturePath).Hash
            $id = Submit $fixturePath @('native-snapshot','part-metadata') @() '' $fixture
            $job = WaitJob $id @('Partial')
            $snapshot = (JsonRequest 'GET' "/api/v1/jobs/$id/outputs/native-snapshot").Body
            $metadata = (JsonRequest 'GET' "/api/v1/jobs/$id/outputs/part-metadata").Body
            $snapshot | ConvertTo-Json -Depth 20 | Set-Content (Join-Path $run ($fixture + '.snapshot.json'))
            $metadata | ConvertTo-Json -Depth 20 | Set-Content (Join-Path $run ($fixture + '.metadata.json'))
            Assert ($snapshot.topology.solid_count -eq 0) 'no solid bodies invented'
            Assert ($null -eq $snapshot.physical.volume_mm3 -and $null -eq $snapshot.physical.mass_kg -and $null -eq $snapshot.physical.density_kg_m3) 'unavailable native physical measurements remain null'
            Assert ($null -eq $metadata.geometry.volume_mm3 -and $metadata.quality.sections.geometry.status -in @('partial','unavailable')) 'an unmeasured volume is left out and geometry quality is incomplete'
            Assert ($metadata.quality.sections.physical.status -eq 'partial' -and $job.result.warnings.Count -gt 0) 'incomplete physical quality reaches API warnings'
            Assert (($metadata.quality.warnings.text -join ' ') -match 'is missing|were unavailable') 'missing geometry warning retained'
            if ($fixture -eq 'empty-part.prt') {
                Assert ($snapshot.bodies.Count -eq 0 -and $null -eq $snapshot.physical) 'empty native part has no bodies or physical evidence'
                Assert ($metadata.quality.sections.geometry.status -eq 'unavailable') 'empty geometry is unavailable'
            } else {
                Assert ($snapshot.bodies.Count -eq 1 -and $snapshot.bodies[0].kind -eq 'sheet') 'sheet body evidence preserved'
                Assert ($snapshot.topology.sheet_body_count -eq 1 -and $snapshot.topology.face_count -eq 1 -and $snapshot.topology.edge_count -eq 4) 'sheet topology preserved'
                Assert ([Math]::Abs($snapshot.physical.bounds.size.x_mm - 10.0) -lt 0.0001 -and [Math]::Abs($snapshot.physical.bounds.size.y_mm - 20.0) -lt 0.0001 -and [Math]::Abs($snapshot.physical.bounds.size.z_mm) -lt 0.0001) 'planar sheet dimensions captured'
                Assert ($metadata.quality.sections.geometry.status -eq 'partial') 'unmeasured sheet physical evidence remains partial'
            }
            Assert ((Get-FileHash -LiteralPath $fixturePath).Hash -eq $fixtureHash) 'edge-case fixture unchanged'
            $checks.Add("${fixture}: native evidence preserved; no fabricated solid measurements; incomplete normalized quality")
            Write-Output "Incomplete-geometry behavior verified for $fixture."
        }
    } elseif ($MultiBodyOnly) {
        foreach ($fixture in @('multibody-metric.prt', 'multibody-inch.prt')) {
            $fixturePath = Join-Path $repo ('artifacts\multibody-fixtures\' + $fixture)
            $fixtureHash = (Get-FileHash -LiteralPath $fixturePath).Hash
            $id = Submit $fixturePath @('native-snapshot','part-metadata') @() '' $fixture
            $null = WaitJob $id @('Partial','ReadyToPublish')
            $snapshot = (JsonRequest 'GET' "/api/v1/jobs/$id/outputs/native-snapshot").Body
            $snapshot | ConvertTo-Json -Depth 20 | Set-Content (Join-Path $run ($fixture + '.snapshot.json'))
            Assert ($snapshot.topology.solid_count -eq 2 -and $snapshot.bodies.Count -eq 2) 'two solid bodies captured'
            Assert ($snapshot.topology.face_count -eq 12 -and $snapshot.topology.edge_count -eq 24 -and $snapshot.topology.vertex_count -eq 16) 'disjoint block topology counted'
            $p = $snapshot.physical
            Assert ($null -ne $p -and $null -ne $p.center_of_mass) 'aggregate physical evidence exists'
            Assert ([Math]::Abs($p.volume_mm3 - 8000.0) -lt 0.0001) 'aggregate volume'
            Assert ([Math]::Abs($p.surface_area_mm2 - 3200.0) -lt 0.0001) 'aggregate surface area'
            Assert ([Math]::Abs($p.mass_kg - 0.022) -lt 0.000001) 'aggregate kg mass from explicit body densities'
            Assert ([Math]::Abs($p.density_kg_m3 - 2750.0) -lt 0.01) 'aggregate density'
            $expected = @(
                @{axis='x_mm'; min=-5.0; max=120.0; center=80.0},
                @{axis='y_mm'; min=-40.0; max=40.0; center=(-0.38 / 0.022)},
                @{axis='z_mm'; min=10.0; max=60.0; center=(0.51 / 0.022)}
            )
            foreach ($coordinate in $expected) {
                $axis = $coordinate.axis
                Assert ([Math]::Abs($p.bounds.min.$axis - $coordinate.min) -lt 0.0001) 'absolute minimum unaffected by WCS'
                Assert ([Math]::Abs($p.bounds.max.$axis - $coordinate.max) -lt 0.0001) 'absolute maximum unaffected by WCS'
                Assert ([Math]::Abs($p.center_of_mass.$axis - $coordinate.center) -lt 0.0001) 'mass-weighted absolute centroid unaffected by WCS'
            }
            $bodyMasses = @($snapshot.bodies | ForEach-Object { $_.physical.mass_kg } | Sort-Object)
            Assert ([Math]::Abs($bodyMasses[0] - 0.006) -lt 0.000001 -and [Math]::Abs($bodyMasses[1] - 0.016) -lt 0.000001) 'per-body mass evidence retained'
            Assert ($null -eq $p.material) 'no material assignment inferred from density'
            Assert ((Get-FileHash -LiteralPath $fixturePath).Hash -eq $fixtureHash) 'multibody fixture unchanged'
            $checks.Add("${fixture}: explicit density, aggregate physical evidence, topology, and absolute frame with rotated WCS")
            Write-Output "Multi-body measurements verified for $fixture."
        }
    } elseif ($RoundTripOnly) {
        foreach ($fixture in @('inch-block.prt', 'metric-block.prt')) {
            $fixturePath = Join-Path $repo ('artifacts\unit-fixtures\' + $fixture)
            $fixtureHash = (Get-FileHash -LiteralPath $fixturePath).Hash
            $id = Submit $fixturePath @('native-snapshot','step') @() '' $fixture
            $job = WaitJob $id @('Partial','ReadyToPublish')
            $original = (JsonRequest 'GET' "/api/v1/jobs/$id/outputs/native-snapshot").Body
            $step = Join-Path $run ($fixture + '.step')
            $stepBytes = $client.GetByteArrayAsync($base + "/api/v1/jobs/$id/outputs/step").GetAwaiter().GetResult()
            [IO.File]::WriteAllBytes($step, $stepBytes)
            $stepHash = (Get-FileHash -LiteralPath $step).Hash
            $importedPath = Join-Path $run ($fixture + '.imported.prt')
            $savedInput = $env:MODELRYX_NX_TEST_STEP_INPUT
            $savedOutput = $env:MODELRYX_NX_TEST_STEP_OUTPUT
            $savedNx = $env:UGII_BASE_DIR
            $runner = $null
            try {
                $env:MODELRYX_NX_TEST_STEP_INPUT = $step
                $env:MODELRYX_NX_TEST_STEP_OUTPUT = $importedPath
                $env:UGII_BASE_DIR = $NxDirectory
                $journal = Join-Path $repo 'tests\import_native_test_step.py'
                $runner = Start-Process -FilePath (Join-Path $NxDirectory 'NXBIN\run_journal.exe') -ArgumentList ('"' + $journal + '"') -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $run ($fixture + '.import.log')) -RedirectStandardError (Join-Path $run ($fixture + '.import.err'))
                # Keep the handle before exit; Windows PowerShell's Start-Process otherwise
                # may leave ExitCode unset even after a successful WaitForExit.
                $null = $runner.Handle
                if (!$runner.WaitForExit(240000)) {
                    & taskkill.exe /PID $runner.Id /T /F | Out-Null
                    throw 'NX STEP import exceeded 240 seconds'
                }
                $runner.Refresh()
                Assert ($runner.ExitCode -eq 0 -and (Test-Path -LiteralPath $importedPath)) "NX STEP re-import succeeded (exit $($runner.ExitCode)); see import logs"
            } finally {
                if ($runner) { $runner.Dispose() }
                $env:MODELRYX_NX_TEST_STEP_INPUT = $savedInput
                $env:MODELRYX_NX_TEST_STEP_OUTPUT = $savedOutput
                $env:UGII_BASE_DIR = $savedNx
            }
            $importedHash = (Get-FileHash -LiteralPath $importedPath).Hash
            Write-Output "STEP re-imported for $fixture; comparing native evidence."
            $id = Submit $importedPath @('native-snapshot') @() '' ([IO.Path]::GetFileName($importedPath))
            $null = WaitJob $id @('Partial','ReadyToPublish')
            $imported = (JsonRequest 'GET' "/api/v1/jobs/$id/outputs/native-snapshot").Body
            $original | ConvertTo-Json -Depth 20 | Set-Content (Join-Path $run ($fixture + '.original.json'))
            $imported | ConvertTo-Json -Depth 20 | Set-Content (Join-Path $run ($fixture + '.roundtrip.json'))
            foreach ($property in @('volume_mm3','surface_area_mm2')) {
                $expected = $original.physical.$property
                $actual = $imported.physical.$property
                Assert ($null -ne $expected -and $null -ne $actual -and [Math]::Abs($expected - $actual) -le [Math]::Max(0.0001, [Math]::Abs($expected) * 0.000001)) "$fixture round-trip $property"
            }
            foreach ($axis in @('x_mm','y_mm','z_mm')) {
                foreach ($corner in @('min','max')) {
                    Assert ([Math]::Abs($original.physical.bounds.$corner.$axis - $imported.physical.bounds.$corner.$axis) -lt 0.0001) "$fixture round-trip bounds"
                }
                Assert ([Math]::Abs($original.physical.center_of_mass.$axis - $imported.physical.center_of_mass.$axis) -lt 0.0001) "$fixture round-trip centroid"
            }
            Assert ($original.topology.solid_count -gt 0 -and $original.topology.solid_count -eq $imported.topology.solid_count) 'solid count preserved'
            Assert ((Get-FileHash -LiteralPath $fixturePath).Hash -eq $fixtureHash) 'native source fixture unchanged'
            Assert ((Get-FileHash -LiteralPath $step).Hash -eq $stepHash) 'STEP input unchanged by import'
            Assert ((Get-FileHash -LiteralPath $importedPath).Hash -eq $importedHash) 'derived native part unchanged by extraction'
            $checks.Add("$fixture AP242 re-import preserves volume, area, bounds, centroid and solid count")
            Write-Output "STEP round-trip geometry verified for $fixture."
        }
    } elseif ($CrashRecovery) {
        $controlId = Submit $source @('native-snapshot') @() ('0' * 64)
        $null = WaitJob $controlId @('Failed')
        $id = Submit $source @('native-snapshot','step')
        $before = WaitJob $id @('Extracting')
        $child = $null
        for ($i = 0; $i -lt 40; $i++) {
            $child = Get-CimInstance Win32_Process -Filter "ParentProcessId=$($process.Id)" |
                Where-Object { $_.Name -eq 'Modelryx.NX.Adapter.exe' -and $_.ExecutablePath -eq $adapter } |
                Select-Object -First 1
            if ($child) { break }
            Start-Sleep -Milliseconds 100
        }
        Assert ($null -ne $child) 'real native adapter process started'
        $orphan = [Diagnostics.Process]::GetProcessById($child.ProcessId)
        $orphanedProcesses.Add($orphan)
        $snapshotPath = Join-Path $run ('jobs\' + $id.Replace('-', '') + '\workspace\adapter\nx.snapshot.json')
        $nativeDeadline = [DateTime]::UtcNow.AddSeconds(180)
        while (!(Test-Path -LiteralPath $snapshotPath) -and [DateTime]::UtcNow -lt $nativeDeadline) {
            Assert (!$orphan.HasExited) 'native adapter remains active until snapshot capture'
            Start-Sleep -Milliseconds 50
        }
        Assert (Test-Path -LiteralPath $snapshotPath) 'NX has captured native evidence before simulated crash'
        Assert (!$orphan.HasExited) 'native adapter still active at crash boundary'
        $before = (JsonRequest 'GET' "/api/v1/jobs/$id").Body
        Assert ($before.state -eq 'Extracting') 'worker remains in native execution at crash boundary'
        $before | ConvertTo-Json -Depth 20 | Set-Content (Join-Path $run 'before-crash-job.json')
        RestartApiOnly
        $recovered = WaitJob $id @('Failed') 30
        Assert ($recovered.error.code -eq 'NX_ADAPTER_TERMINATION_UNCONFIRMED') 'interrupted native execution is not automatically retried'
        Assert (!$recovered.error.retryable) 'unconfirmed termination is non-retryable'
        Assert ($recovered.processingAttempts -eq $before.processingAttempts) 'no second processing attempt'
        Assert ((JsonRequest 'GET' "/api/v1/jobs/$id/outputs/native-snapshot").Code -eq 404) 'interrupted job exposes no outputs'
        $recovered | ConvertTo-Json -Depth 20 | Set-Content (Join-Path $run 'after-crash-job.json')
        $checks.Add('API crash during a real native adapter process recovers as non-retryable unconfirmed termination')
        Write-Output 'Native crash recovery verified.'

        # Age only this test's terminal journals to exercise startup retention without waiting an hour.
        $process.Kill()
        Assert ($process.WaitForExit(10000)) 'API stopped before aging test journals'
        $process.Dispose()
        $process = $null
        foreach ($jobId in @($id, $controlId)) {
            $journal = Join-Path $run ('jobs\' + $jobId.Replace('-', '') + '\job.json')
            $record = Get-Content -LiteralPath $journal -Raw | ConvertFrom-Json
            $record.updatedAt = [DateTimeOffset]::UtcNow.AddHours(-2).ToString('o')
            $record | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath $journal
        }
        $process = StartApi
        $retained = $null
        $deleted = $false
        for ($i = 0; $i -lt 40; $i++) {
            if ($process.HasExited) { throw 'API exited during retention startup.' }
            try {
                $lookup = JsonRequest 'GET' "/api/v1/jobs/$id"
                $deleted = (JsonRequest 'GET' "/api/v1/jobs/$controlId").Code -eq 404
                if ($lookup.Code -eq 200 -and $deleted) { $retained = $lookup.Body; break }
            } catch { }
            Start-Sleep -Milliseconds 250
        }
        Assert ($null -ne $retained -and $deleted) 'retention deletes ordinary failed control but preserves unconfirmed job'
        $workspace = Join-Path $run ('jobs\' + $id.Replace('-', '') + '\workspace')
        Assert (Test-Path -LiteralPath $workspace) 'unconfirmed native workspace retained'
        Assert ($retained.processingAttempts -eq $before.processingAttempts) 'repeated restart does not reprocess job'
        $newChildren = @(Get-CimInstance Win32_Process -Filter "ParentProcessId=$($process.Id)" | Where-Object Name -eq 'Modelryx.NX.Adapter.exe')
        Assert ($newChildren.Count -eq 0) 'restarted API has no duplicate adapter'
        $metrics = $client.GetStringAsync($base + '/metrics').GetAwaiter().GetResult()
        Assert ($metrics -match '(?m)^MODELRYX_nx_jobs_retained_unconfirmed_termination 1\r?$') 'retained termination metric is one'
        $metrics | Set-Content (Join-Path $run 'recovery-metrics.txt')
        $checks.Add('Repeated restart preserves unconfirmed workspace beyond retention while ordinary expired job is cleaned')
        $checks.Add('No duplicate native adapter; retained-termination metric is accurate')
    } elseif ($StepRepeats -gt 0) {
        $preprocessor = Join-Path $repo 'src\Modelryx.NX.Preprocessor\bin\Release\net8.0\Modelryx.NX.Preprocessor.dll'
        $package = Join-Path $run 'block.zip'
        & $Dotnet $preprocessor $source $package | Set-Content (Join-Path $run 'package-build.json')
        Assert ($LASTEXITCODE -eq 0) 'repetition package built'
        $results = @()
        for ($iteration = 1; $iteration -le $StepRepeats; $iteration++) {
            $upload = $(if ($iteration % 2) { $source } else { $package })
            $timer = [Diagnostics.Stopwatch]::StartNew()
            $id = Submit $upload @('native-snapshot','part-metadata','step')
            $job = WaitJob $id @('Failed','Partial','ReadyToPublish')
            $timer.Stop()
            $job | ConvertTo-Json -Depth 20 | Set-Content (Join-Path $run ("repeat-$iteration-job.json"))
            $step = @($job.result.outputs | Where-Object role -eq 'step')
            $results += [pscustomobject]@{iteration=$iteration; jobId=$id; input=[IO.Path]::GetExtension($upload); state=$job.state;
                elapsedSeconds=$timer.Elapsed.TotalSeconds; error=$job.error; stepPresent=($step.Count -eq 1)}
            $results | ConvertTo-Json -Depth 10 | Set-Content (Join-Path $run 'repetitions.json')
            Write-Output "STEP repetition $iteration/$StepRepeats : $($job.state) $($job.error.message)"
            if ($step.Count -eq 1) {
                $bytes = $client.GetByteArrayAsync($base + $step[0].downloadUrl).GetAwaiter().GetResult()
                $download = Join-Path $run ("repeat-$iteration.step")
                [IO.File]::WriteAllBytes($download, $bytes)
                Assert ((Get-FileHash $download).Hash.ToLowerInvariant() -eq $step[0].sha256) 'repeated STEP download hash'
            }
        }
        Assert (@($results | Where-Object { !$_.stepPresent }).Count -eq 0) "all repeated STEP exports succeeded; see $run\repetitions.json"
        $checks.Add("$StepRepeats sequential STEP jobs across raw and packaged inputs succeeded with verified downloads")
    } elseif ($UnitsOnly) {
        $measurements = @()
        foreach ($fixture in @('inch-block.prt', 'metric-block.prt')) {
            $fixturePath = Join-Path $repo ('artifacts\unit-fixtures\' + $fixture)
            $fixtureHash = (Get-FileHash -LiteralPath $fixturePath).Hash
            $id = Submit $fixturePath @('native-snapshot','part-metadata') @() '' $fixture
            $job = WaitJob $id @('Partial','ReadyToPublish')
            $snapshot = (JsonRequest 'GET' "/api/v1/jobs/$id/outputs/native-snapshot").Body
            $snapshot | ConvertTo-Json -Depth 20 | Set-Content (Join-Path $run ($fixture + '.snapshot.json'))
            $p = $snapshot.physical
            Assert ($null -ne $p) 'native physical evidence exists'
            Assert ([Math]::Abs($p.volume_mm3 - 98322.384) -lt 0.01) "$fixture volume is mm3"
            Assert ([Math]::Abs($p.surface_area_mm2 - 14193.52) -lt 0.01) "$fixture area is mm2"
            Assert ([Math]::Abs($p.center_of_mass.x_mm - 12.7) -lt 0.0001) "$fixture centroid X is mm"
            Assert ([Math]::Abs($p.center_of_mass.y_mm - 25.4) -lt 0.0001) "$fixture centroid Y is mm"
            Assert ([Math]::Abs($p.center_of_mass.z_mm - 38.1) -lt 0.0001) "$fixture centroid Z is mm"
            Assert ((Get-FileHash -LiteralPath $fixturePath).Hash -eq $fixtureHash) 'generated fixture unchanged'
            $measurements += $p
        }
        Assert ([Math]::Abs($measurements[0].mass_kg - $measurements[1].mass_kg) -lt 0.0001) 'equivalent native blocks report equal kg mass'
        $checks.Add('Equivalent inch and metric blocks produce expected metric volume, area and centroid, and equal kg mass')
    } elseif ($DrawingOnly) {
        $drawing = Join-Path $NxDirectory 'UGOPEN\SampleNXOpenApplications\DotNet\TitleBlock\DrawingSheet.prt'
        $drawingHash = (Get-FileHash -LiteralPath $drawing).Hash
        $drawingCopy = Join-Path $run 'drawing.prt'
        Copy-Item -LiteralPath $drawing -Destination $drawingCopy
        $id = Submit $drawingCopy @('native-snapshot') @() '' 'drawing.prt' 'drawing'
        $job = WaitJob $id @('Failed','Partial','ReadyToPublish')
        $job | ConvertTo-Json -Depth 20 | Set-Content (Join-Path $run 'drawing-job.json')
        Assert ($job.state -eq 'Failed' -and $job.error.code -eq 'NX_EXTRACTION_FAILED' -and $job.error.message -match 'drawing') 'unimplemented drawing extraction is explicitly rejected'
        Assert ((Get-FileHash -LiteralPath $drawing).Hash -eq $drawingHash) 'installed drawing source unchanged'
        Assert ((Get-FileHash -LiteralPath $drawingCopy).Hash -eq $drawingHash) 'copied drawing source unchanged'
        $checks.Add('Real native drawing rejected without misclassifying it as a part')
    } elseif ($TimeoutOnly) {
        $id = Submit $source @('native-snapshot')
        $job = WaitJob $id @('Failed') 40
        Assert ($job.error.code -eq 'NX_ADAPTER_TIMEOUT') 'native timeout is reported with confirmed adapter termination'
        $checks.Add('Actual native adapter timeout terminates and fails the job')
    } else {
        $upload = $source
        if ($Extended) {
            $preprocessor = Join-Path $repo 'src\Modelryx.NX.Preprocessor\bin\Release\net8.0\Modelryx.NX.Preprocessor.dll'
            Assert (Test-Path $preprocessor) 'Release Preprocessor build exists'
            $upload = Join-Path $run 'block.zip'
            & $Dotnet $preprocessor $source $upload | Set-Content (Join-Path $run 'package-build.json')
            Assert ($LASTEXITCODE -eq 0) 'native package built'
        }
        $id = Submit $upload @('native-snapshot','part-metadata','model-preview','step')
        Write-Output "Native API job submitted: $id"
        $job = WaitJob $id @('Partial','ReadyToPublish')
        $job | ConvertTo-Json -Depth 20 | Set-Content (Join-Path $run 'success-job.json')
        foreach ($role in @('native-snapshot','part-metadata','model-preview','step')) {
            $output = $job.result.outputs | Where-Object role -eq $role
            Assert ($null -ne $output) "required output $role exists"
            $bytes = $client.GetByteArrayAsync($base + $output.downloadUrl).GetAwaiter().GetResult()
            $download = Join-Path $run ($role + '.download')
            [IO.File]::WriteAllBytes($download, $bytes)
            Assert ($bytes.Length -eq $output.size) "$role download size"
            Assert ((Get-FileHash $download).Hash.ToLowerInvariant() -eq $output.sha256) "$role download hash"
        }
        $checks.Add('Native API extraction, STEP export, normalized outputs, authenticated downloads and hashes')
        Write-Output 'Native API outputs verified.'

        if ($Extended) {
            $successId = $id
            $beforeRestart = $job
            $checks.Add('Manifest-bearing native ZIP reconstructed and processed with STEP export')
            & taskkill.exe /PID $process.Id /T /F | Out-Null
            Assert ($process.WaitForExit(10000)) 'completed-job API stopped'
            $process.Dispose()
            $process = StartApi
            $recovered = $null
            for ($i = 0; $i -lt 40; $i++) {
                if ($process.HasExited) { throw 'API exited during restart.' }
                try {
                    $lookup = JsonRequest 'GET' "/api/v1/jobs/$successId"
                    if ($lookup.Code -eq 200) { $recovered = $lookup.Body; break }
                } catch { }
                Start-Sleep -Milliseconds 250
            }
            Assert ($null -ne $recovered) 'completed native job recovered'
            Assert ($recovered.state -eq $beforeRestart.state) 'recovered terminal state preserved'
            Assert ($recovered.processingAttempts -eq $beforeRestart.processingAttempts) 'completed native job not reprocessed'
            foreach ($output in $beforeRestart.result.outputs) {
                $bytes = $client.GetByteArrayAsync($base + $output.downloadUrl).GetAwaiter().GetResult()
                $download = Join-Path $run ($output.role + '.recovered.download')
                [IO.File]::WriteAllBytes($download, $bytes)
                Assert ((Get-FileHash $download).Hash.ToLowerInvariant() -eq $output.sha256) 'recovered download hash'
            }
            $recovered | ConvertTo-Json -Depth 20 | Set-Content (Join-Path $run 'recovered-job.json')
            $checks.Add('Completed native job and all downloads recover after API restart without reprocessing')
            Write-Output 'Native API restart recovery verified.'

            $tampered = Join-Path $run 'tampered.zip'
            Copy-Item -LiteralPath $upload -Destination $tampered
            $zip = [IO.Compression.ZipFile]::Open($tampered, [IO.Compression.ZipArchiveMode]::Update)
            try {
                $entry = $zip.GetEntry('Modelryx-nx-package.json')
                $reader = New-Object IO.StreamReader ($entry.Open())
                try { $manifest = $reader.ReadToEnd() | ConvertFrom-Json } finally { $reader.Dispose() }
                $manifest.files[0].sha256 = '0' * 64
                $entry.Delete()
                $writer = New-Object IO.StreamWriter ($zip.CreateEntry('Modelryx-nx-package.json').Open())
                try { $writer.Write(($manifest | ConvertTo-Json -Depth 20)) } finally { $writer.Dispose() }
            } finally { $zip.Dispose() }
            $id = Submit $tampered @('native-snapshot')
            $job = WaitJob $id @('Failed')
            Assert ($job.error.code -eq 'NX_OUTPUT_INVALID' -and $job.error.stage -eq 'reconstructing_package') 'package inventory hash rejected during reconstruction'
            Assert ((JsonRequest 'GET' "/api/v1/jobs/$id/outputs/native-snapshot").Code -eq 404) 'failed package exposes no outputs'
            $checks.Add('Tampered package manifest fails reconstruction and exposes no outputs')

        } else {
        $bad = Join-Path $run 'invalid.prt'
        [IO.File]::WriteAllText($bad, 'This is not an NX part.')
        $id = Submit $bad @('native-snapshot')
        $job = WaitJob $id @('Failed')
        Assert ($job.error.code -eq 'NX_EXTRACTION_FAILED') 'invalid native document fails extraction'
        $checks.Add('Invalid native document returns NX_EXTRACTION_FAILED')

        $id = Submit $source @('native-snapshot') @() ('0' * 64)
        $job = WaitJob $id @('Failed')
        Assert ($job.error.code -eq 'NX_SOURCE_INVALID') 'source hash mismatch fails before NX extraction'
        $checks.Add('Source hash mismatch is rejected before native processing')

        $id = Submit $source @('native-snapshot') @('parasolid')
        $job = WaitJob $id @('Partial')
        Assert (@($job.result.outputs | Where-Object role -eq 'native-snapshot').Count -eq 1) 'partial export preserves native snapshot'
        Assert (@($job.result.outputs | Where-Object role -eq 'parasolid').Count -eq 0) 'unsupported export is not fabricated'
        $job | ConvertTo-Json -Depth 20 | Set-Content (Join-Path $run 'partial-job.json')
        $checks.Add('Unsupported preferred export preserves metadata as Partial')

        $id = Submit $source @('native-snapshot','step')
        $null = WaitJob $id @('Extracting')
        Assert ((JsonRequest 'POST' "/api/v1/jobs/$id/cancel").Code -eq 202) 'cancellation accepted'
        $job = WaitJob $id @('Cancelled') 40
        Assert ($job.error.code -eq 'JOB_CANCELLED') 'native cancellation confirmed'
        $checks.Add('Cancellation during native extraction terminates the adapter')
        }
    }
    Assert ((Get-Sha256 $source).Hash -eq $originalHash) 'source copy unchanged'
    Assert ((Get-Sha256 $sample).Hash -eq $originalHash) 'installed source unchanged'
    $checks.Add('Source copy and installed sample hashes unchanged')
    $checks | ConvertTo-Json | Set-Content (Join-Path $run 'checks.json')
    Write-Output "PASS: $($checks.Count) checks. Evidence: $run"
} finally {
    $client.Dispose()
    if ($process -and !$process.HasExited) {
        # Stop only this test's API and descendants, including an adapter still active after a failed assertion.
        & taskkill.exe /PID $process.Id /T /F | Out-Null
        $process.WaitForExit(10000) | Out-Null
    }
    if ($process) { $process.Dispose() }
    foreach ($copy in $apiLogCopies) {
        try { $null = $copy.task.Wait(5000) } catch { }
        $copy.stream.Dispose()
    }
    foreach ($orphan in $orphanedProcesses) {
        try {
            if (!$orphan.HasExited) {
                & taskkill.exe /PID $orphan.Id /T /F | Out-Null
                Assert ($orphan.WaitForExit(10000)) 'test orphan adapter terminated'
            }
        } finally { $orphan.Dispose() }
    }
}

