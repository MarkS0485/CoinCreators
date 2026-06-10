<#
.SYNOPSIS
    Publish the self-contained, single-file forge-agent for the cloud build boxes.

.DESCRIPTION
    Produces a linux-x64, self-contained, single-file `forge-agent` (no .NET runtime needed
    on the box, so the on-box Dockerfile just COPYs the binary) and copies it into the
    artifact-serving directory the portal streams from:

        src\Foundry.Core\App_Data\artifacts\forge-agent

    The artifacts directory is gitignored — published binaries are NEVER committed. Re-run this
    whenever the agent changes (it is the same binary every box fetches via a short-lived signed URL).

    Cross-publish from Windows to linux-x64 is fully supported by the .NET SDK.

.PARAMETER AgentProject
    Path to Forge.Agent.csproj. Defaults to the on-disk dev-switch sibling repo
    (..\Forge\src or ..\CoinCreators\src), matching Foundry.Core.csproj's ForgeSrcRoot probe.

.PARAMETER Configuration
    Build configuration. Default Release.

.EXAMPLE
    .\tools\publish-agent.ps1
#>
[CmdletBinding()]
param(
    [string]$AgentProject,
    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'

# Repo root = parent of this tools\ folder.
$repoRoot = Split-Path -Parent $PSScriptRoot

# Resolve the agent csproj the same way Foundry.Core.csproj resolves the Forge dev-switch:
# prefer the renamed Forge\ repo, fall back to the pre-rename CoinCreators\ folder.
if (-not $AgentProject) {
    $candidates = @(
        (Join-Path $repoRoot '..\Forge\src\Forge.Agent\Forge.Agent.csproj'),
        (Join-Path $repoRoot '..\CoinCreators\src\Forge.Agent\Forge.Agent.csproj')
    )
    foreach ($c in $candidates) {
        if (Test-Path $c) { $AgentProject = (Resolve-Path $c).Path; break }
    }
}

if (-not $AgentProject -or -not (Test-Path $AgentProject)) {
    Write-Error "Could not find Forge.Agent.csproj. Pass -AgentProject <path> (looked for the Forge\ and CoinCreators\ siblings of $repoRoot)."
}

$AgentProject = (Resolve-Path $AgentProject).Path
Write-Host "Agent project : $AgentProject"

# Output: the artifact-serving directory the portal streams from (gitignored).
$artifactsDir = Join-Path $repoRoot 'src\Foundry.Core\App_Data\artifacts\forge-agent'
New-Item -ItemType Directory -Force -Path $artifactsDir | Out-Null

# Stage into a scratch publish dir, then copy ONLY the single-file binary into the artifacts dir
# (so no .pdb / extra files leak into what the boxes fetch).
$publishDir = Join-Path $repoRoot 'src\Foundry.Core\App_Data\artifacts\_publish-agent'
if (Test-Path $publishDir) { Remove-Item -Recurse -Force $publishDir }
New-Item -ItemType Directory -Force -Path $publishDir | Out-Null

Write-Host "Publishing linux-x64 self-contained single-file forge-agent ($Configuration)..."

# Self-contained + single-file + no runtime dependency. IncludeNativeLibrariesForSelfExtract keeps the
# native bits inside the one file so the on-box COPY is a single artifact.
& dotnet publish $AgentProject `
    -c $Configuration `
    -r linux-x64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:DebugType=none `
    -p:DebugSymbols=false `
    -o $publishDir

if ($LASTEXITCODE -ne 0) {
    Write-Error "dotnet publish failed with exit code $LASTEXITCODE."
}

# The published single-file binary (assembly name is forge-agent; linux has no extension).
$binary = Join-Path $publishDir 'forge-agent'
if (-not (Test-Path $binary)) {
    Write-Error "Expected single-file output '$binary' was not produced."
}

$dest = Join-Path $artifactsDir 'forge-agent'
Copy-Item -Force $binary $dest

# Tidy the scratch publish dir; keep only the served binary.
Remove-Item -Recurse -Force $publishDir

$size = (Get-Item $dest).Length
$sizeMb = [math]::Round($size / 1MB, 1)
Write-Host ""
Write-Host "forge-agent published:"
Write-Host "  path : $dest"
Write-Host "  size : $size bytes ($sizeMb MB)"
