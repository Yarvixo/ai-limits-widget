# Publishes the widget and the Claude status-line bridge into publish\win-x64.
# Framework-dependent by default (needs the .NET 9 Desktop Runtime);
# -SelfContained bundles the runtime and makes much larger files.
param(
    [switch]$SelfContained
)

$ErrorActionPreference = 'Stop'
$outputPath = Join-Path $PSScriptRoot 'publish\win-x64'
$selfContainedValue = if ($SelfContained) { 'true' } else { 'false' }
$projects = @(
    (Join-Path $PSScriptRoot 'src\AiLimitsWidget\AiLimitsWidget.csproj'),
    (Join-Path $PSScriptRoot 'src\AiLimitsWidget.ClaudeStatusLine\AiLimitsWidget.ClaudeStatusLine.csproj')
)

foreach ($project in $projects) {
    dotnet publish $project `
        -c Release `
        -r win-x64 `
        --self-contained $selfContainedValue `
        -p:PublishSingleFile=true `
        -p:DebugType=None `
        -p:DebugSymbols=false `
        -o $outputPath

    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed with exit code $LASTEXITCODE for $project."
    }
}

Write-Host "Done: $outputPath\AiLimitsWidget.exe"
Write-Host "      $outputPath\ai-limits-claude-statusline.exe"
