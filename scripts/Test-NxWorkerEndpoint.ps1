[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [uri]$WorkerUrl,
    [string]$WorkerKey = $(if ($env:Worker__ApiKey) { $env:Worker__ApiKey } else { $env:MODELRYX_INTERNAL_WORKER_KEY }),
    [ValidateRange(1, 120)]
    [int]$TimeoutSeconds = 10,
    [switch]$RequireReady
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Net.Http

if ($WorkerUrl.Scheme -notin @('http', 'https') -or [string]::IsNullOrWhiteSpace($WorkerUrl.Host)) {
    throw 'WorkerUrl must be an HTTP or HTTPS URL with a host.'
}
if ([string]::IsNullOrWhiteSpace($WorkerKey)) {
    throw 'WorkerKey is required. Set Worker__ApiKey (or the legacy MODELRYX_INTERNAL_WORKER_KEY), or pass -WorkerKey.'
}

$baseUrl = $WorkerUrl.AbsoluteUri.TrimEnd('/')
$client = [System.Net.Http.HttpClient]::new()
$client.Timeout = [TimeSpan]::FromSeconds($TimeoutSeconds)

function Invoke-NxWorkerGet {
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [switch]$Authenticated
    )

    $request = [System.Net.Http.HttpRequestMessage]::new(
        [System.Net.Http.HttpMethod]::Get,
        "$baseUrl$Path"
    )
    if ($Authenticated) {
        $request.Headers.Add('X-Modelryx-Worker-Key', $WorkerKey)
    }
    $response = $null
    try {
        $response = $client.SendAsync($request).GetAwaiter().GetResult()
        $content = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
        $body = if ([string]::IsNullOrWhiteSpace($content)) { $null } else { $content | ConvertFrom-Json }
        return [pscustomobject]@{
            StatusCode = [int]$response.StatusCode
            Body = $body
        }
    }
    finally {
        if ($null -ne $response) { $response.Dispose() }
        $request.Dispose()
    }
}

try {
    $health = Invoke-NxWorkerGet -Path '/health'
    if ($health.StatusCode -ne 200 -or $health.Body.cadSystem -ne 'siemens_nx') {
        throw "Health check did not identify a Siemens NX worker (HTTP $($health.StatusCode))."
    }

    $capabilities = Invoke-NxWorkerGet -Path '/api/v1/capabilities' -Authenticated
    if ($capabilities.StatusCode -ne 200) {
        throw "Capabilities check failed with HTTP $($capabilities.StatusCode). Check the shared worker key."
    }
    if ($capabilities.Body.cadSystem -ne 'siemens_nx' -or -not (@($capabilities.Body.contractVersions) -contains '1.0')) {
        throw 'Endpoint does not advertise the Siemens NX worker contract 1.0.'
    }

    $readiness = Invoke-NxWorkerGet -Path '/ready' -Authenticated
    $productionGate = if ($readiness.StatusCode -eq 200 -and $readiness.Body.status -eq 'ready') {
        'READY'
    }
    elseif ($readiness.StatusCode -eq 503 -and $readiness.Body.status -eq 'not_ready') {
        'NOT_READY'
    }
    elseif ($readiness.StatusCode -eq 503 -and $readiness.Body.status -eq 'starting') {
        'STARTING'
    }
    else {
        'UNKNOWN'
    }

    [pscustomobject]@{
        Endpoint = $baseUrl
        Health = 'ONLINE'
        ProductionGate = $productionGate
        ReadinessCode = $readiness.Body.reasonCode
        ReadinessDetail = $readiness.Body.reason
        AdapterVersion = $capabilities.Body.adapterVersion
        ProductionDocumentKinds = @($capabilities.Body.documentKinds)
        ProductionCapabilities = @($capabilities.Body.capabilities)
        DevelopmentEnabled = [bool]$capabilities.Body.development.enabled
        DevelopmentDocumentKinds = @($capabilities.Body.development.documentKinds)
        DevelopmentCapabilities = @($capabilities.Body.development.capabilities)
    }

    if ($productionGate -ne 'READY') {
        $message = "NX worker production gate is $productionGate"
        if ($readiness.Body.reasonCode) { $message += ": $($readiness.Body.reasonCode)" }
        if ($RequireReady) { throw $message }
        Write-Warning "$message. This probe does not submit jobs or enable routing."
    }
}
finally {
    $client.Dispose()
}

