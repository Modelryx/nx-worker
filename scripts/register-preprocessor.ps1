[CmdletBinding()]
param(
    [string]$WorkerId = 'nx',
    [string]$Version,
    [string]$PreprocessorDirectory = (Join-Path $PSScriptRoot '..\src\Modelryx.NX.Preprocessor\bin\Release\net8.0'),
    [string]$InstallDirectory = "$env:LOCALAPPDATA\Modelryx\LocalCadAgent"
)

$ErrorActionPreference = 'Stop'
$executable = 'Modelryx.NX.Preprocessor.exe'
$preprocessor = Join-Path $PreprocessorDirectory $executable
if (-not (Test-Path -LiteralPath $preprocessor -PathType Leaf)) {
    throw "Preprocessor executable not found at '$preprocessor'. Build or publish the NX preprocessor first."
}
if ([string]::IsNullOrWhiteSpace($Version)) {
    $Version = [Diagnostics.FileVersionInfo]::GetVersionInfo($preprocessor).ProductVersion
    if ([string]::IsNullOrWhiteSpace($Version)) { throw 'Could not determine the preprocessor version. Provide -Version.' }
    $Version = ($Version -split '\+')[0]
}

$installer = Join-Path $InstallDirectory 'app\register-preprocessor.ps1'
if (-not (Test-Path -LiteralPath $installer -PathType Leaf)) {
    throw 'Install or update the Modelryx Local CAD Agent before registering this preprocessor.'
}
& $installer -WorkerId $WorkerId -CadSystem 'siemens_nx' -Version $Version `
    -Extensions @('.prt') -SourceDirectory $PreprocessorDirectory -Executable $executable `
    -InstallDirectory $InstallDirectory
