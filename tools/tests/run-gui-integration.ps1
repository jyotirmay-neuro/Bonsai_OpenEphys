[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$GuiExe,
    [Parameter(Mandatory)][string]$PluginDll,
    [Parameter(Mandatory)][string]$NativeDll,
    [string]$OutputDirectory = (Join-Path ([IO.Path]::GetTempPath()) ('oeconnect-gui-' + [guid]::NewGuid().ToString('N'))),
    [string]$Dotnet = 'dotnet'
)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
foreach ($inputFile in @($GuiExe, $PluginDll, $NativeDll)) {
    if (!(Test-Path -LiteralPath $inputFile -PathType Leaf)) { throw "Missing integration input: $inputFile" }
}
$GuiExe = (Resolve-Path -LiteralPath $GuiExe).Path
$PluginDll = (Resolve-Path -LiteralPath $PluginDll).Path
$NativeDll = (Resolve-Path -LiteralPath $NativeDll).Path
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $OutputDirectory) {
    if (Get-ChildItem -LiteralPath $OutputDirectory -Force | Select-Object -First 1) {
        throw 'Use a new or empty OutputDirectory; previous evidence is never overwritten.'
    }
}
New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
$projectDir = Join-Path $OutputDirectory 'harness'
New-Item -ItemType Directory -Path $projectDir | Out-Null
$productionProject = [Security.SecurityElement]::Escape((Join-Path $repo 'package-bonsai/Bonsai.OEconnect/src/Bonsai.OEconnect/Bonsai.OEconnect.csproj'))
$harnessSource = [Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'GuiIntegrationHarness.cs'))
@"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework>
    <AssemblyName>Bonsai.OEconnect.Tests</AssemblyName><Nullable>enable</Nullable>
    <EnableDefaultCompileItems>false</EnableDefaultCompileItems><NoWarn>NU1701</NoWarn>
  </PropertyGroup>
  <ItemGroup><ProjectReference Include="$productionProject" /><PackageReference Include="Bonsai.System" Version="2.9.3" /><PackageReference Include="System.Reactive.Linq" Version="6.0.1" /><Compile Include="$harnessSource" /></ItemGroup>
</Project>
"@ | Set-Content -LiteralPath (Join-Path $projectDir 'Harness.csproj') -Encoding utf8
& $Dotnet build (Join-Path $projectDir 'Harness.csproj') -c Release --nologo 2>&1 |
    Tee-Object -FilePath (Join-Path $OutputDirectory 'build.log') | Write-Host
if ($LASTEXITCODE -ne 0) { throw 'Integration harness build failed.' }
$binDir = Join-Path $projectDir 'bin/Release/net10.0'
Copy-Item -LiteralPath $NativeDll -Destination (Join-Path $binDir 'oeconnect.dll') -Force
& $Dotnet (Join-Path $binDir 'Bonsai.OEconnect.Tests.dll') $GuiExe $PluginDll $OutputDirectory $repo 2>&1 |
    Tee-Object -FilePath (Join-Path $OutputDirectory 'harness.log') | Write-Host
if ($LASTEXITCODE -ne 0) { throw "GUI integration failed; evidence: $OutputDirectory" }
$result = Get-Content -LiteralPath (Join-Path $OutputDirectory 'result.json') -Raw | ConvertFrom-Json
if (!$result.passed) { throw 'GUI integration did not produce a passing result.' }
Write-Host "Hardware-free GUI integration passed. Evidence: $OutputDirectory"
