# Builds PCManager.exe (and PCManagerHost.exe, the browser relay) into <out> (default: build\).
# Output is a plain .NET Framework 4.8 exe: no NuGet packages, nothing to install on the PC that runs it.
# The compiler is Roslyn from the .NET SDK (needed for modern C#), run against the .NET Framework reference
# assemblies; only the developer machine needs those.
param([string]$Out)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
if (-not $Out) { $Out = Join-Path $root 'build' }
New-Item -ItemType Directory -Force $Out | Out-Null

$csc = Get-ChildItem "$env:ProgramFiles\dotnet\sdk\*\Roslyn\bincore\csc.dll" -ErrorAction SilentlyContinue |
       Sort-Object FullName | Select-Object -Last 1
if (-not $csc) { throw 'The .NET SDK (Roslyn) is needed to build. Install the .NET 8 SDK.' }
$refDir = Get-ChildItem "$env:USERPROFILE\.nuget\packages\microsoft.netframework.referenceassemblies.net48\*\build\.NETFramework\v4.8" -Directory -ErrorAction SilentlyContinue |
          Select-Object -Last 1
if (-not $refDir) {
    # not in the NuGet cache yet: one restore of any net48 project fetches it
    $tmp = Join-Path $env:TEMP 'pcm-refs'; New-Item -ItemType Directory -Force $tmp | Out-Null
    Set-Content (Join-Path $tmp 'r.csproj') '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net48</TargetFramework></PropertyGroup></Project>'
    & dotnet restore (Join-Path $tmp 'r.csproj') -v q | Out-Null
    $refDir = Get-ChildItem "$env:USERPROFILE\.nuget\packages\microsoft.netframework.referenceassemblies.net48\*\build\.NETFramework\v4.8" -Directory | Select-Object -Last 1
}
$ref = $refDir.FullName
$libs = 'mscorlib','System','System.Core','System.Drawing','System.Windows.Forms','System.Management','System.Web.Extensions',
        'System.Web','System.Net.Http','System.Net.Http.WebRequest','System.IO.Compression','System.IO.Compression.FileSystem',
        'System.Xml','System.Xml.Linq','Microsoft.CSharp','WindowsBase','System.Configuration','System.Runtime.Serialization','System.Security'
$refs = @($libs | ForEach-Object { "/r:`"$ref\$_.dll`"" }) + (Get-ChildItem "$ref\Facades\*.dll" | ForEach-Object { "/r:`"$($_.FullName)`"" })

function Compile($name, $sources, $extra) {
    $args = @($csc.FullName, '/noconfig', '/nostdlib+', '/nologo', '/optimize+', '/platform:anycpu', '/langversion:latest', '/nullable:disable',
              '/warn:3', '/nowarn:CS1701,CS1702,CS8981', "/out:$Out\$name") + $extra + $refs + $sources
    & dotnet @args
    if ($LASTEXITCODE -ne 0) { throw "$name failed to build" }
    Write-Host "Built $Out\$name"
}

Compile 'PCManager.exe' @(Get-ChildItem "$root\src" -Filter *.cs -Recurse | ForEach-Object { $_.FullName }) `
    @('/target:winexe', "/win32manifest:$root\app.manifest", "/win32icon:$root\icon.ico", "/resource:$root\data\oui.gz,PCManager.oui.gz")
if (Test-Path "$root\host\Program.cs") {
    Compile 'PCManagerHost.exe' @("$root\host\Program.cs", "$root\src\Engine\Paths.cs") @('/target:exe')
}

# The browser extension always carries the app's version (reloadIfUpdated in the extension reloads it when this changes).
$appVersion = (Get-Item "$Out\PCManager.exe").VersionInfo.ProductVersion
$manifestPath = Join-Path $root 'extension\manifest.json'
$manifest = [IO.File]::ReadAllText($manifestPath)
$stamped = [regex]::Replace($manifest, '("version"\s*:\s*")[^"]*(")', "`${1}$appVersion`${2}", 1)
if ($stamped -ne $manifest) { [IO.File]::WriteAllText($manifestPath, $stamped, (New-Object Text.UTF8Encoding($false))); Write-Host "Extension version set to $appVersion" }
