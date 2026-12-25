# Builds the installer and publishes it as a GitHub release (tag vX.Y.Z) of this repo, which is
# what Settings > About > Update now reads. Run from the repo folder:  .\publish-release.ps1 [-Notes "text"] [-DryRun]
param([string]$Notes = "", [switch]$DryRun)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot



if ((git status --porcelain) -and -not $DryRun) { throw "Commit your changes first: the release should match what is in git." }

& .\build.ps1
$version = (Get-Item .\build\PCManager.exe).VersionInfo.ProductVersion
$tag = "v$version"
# README.md lists every feature and has a Version history: each release must be written up there first.
$readme = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'README.md'))
if (-not $DryRun -and ($readme.IndexOf("### $version ") -lt 0 -or $readme.IndexOf("**Current version: $version**") -lt 0)) {
    throw "README.md has no entry for $version. Add '### $version' to its Version history, update 'Current version', and add or remove features in the list above it."
}
$setup = Join-Path $PSScriptRoot "dist\PCManager-Setup-$version.exe"
& "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe" /Q .\installer.iss
if (-not (Test-Path $setup)) { throw "Installer not found: $setup" }
$hash = (Get-FileHash $setup -Algorithm SHA256).Hash.ToLower()
Write-Host "Built $setup  sha256 $hash"

if ($DryRun) { Write-Host "Dry run: nothing published."; return }
if (-not $Notes) { $Notes = "PC Manager $version" }
# The checksum file lets every copy verify the setup before installing it.
$shaFile = "$setup.sha256"
[IO.File]::WriteAllText($shaFile, "$hash  PCManager-Setup-$version.exe`n")
gh release create $tag $setup $shaFile --repo rafikpatel15/PC-MANAGER --title "PC Manager $version" --notes $Notes
Write-Host "Published $tag"
