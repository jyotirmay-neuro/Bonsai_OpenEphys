[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PackageFile,
    [ValidateSet('net10.0', 'net472')][string]$TargetFramework = 'net10.0',
    [string]$Dotnet = 'dotnet',
    [string]$OutputDirectory = (Join-Path ([IO.Path]::GetTempPath()) ('oeconnect-consumer-' + [guid]::NewGuid().ToString('N')))
)
$ErrorActionPreference = 'Stop'
$PackageFile = (Resolve-Path -LiteralPath $PackageFile).Path
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $OutputDirectory) { throw 'Use a new output directory to preserve earlier evidence.' }
if ($TargetFramework -eq 'net472' -and ![Runtime.InteropServices.RuntimeInformation]::IsOSPlatform([Runtime.InteropServices.OSPlatform]::Windows)) {
    throw 'The Framework consumer fixture requires Windows.'
}
New-Item -ItemType Directory -Path $OutputDirectory,(Join-Path $OutputDirectory 'feed') | Out-Null
Copy-Item -LiteralPath $PackageFile -Destination (Join-Path $OutputDirectory 'feed')
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [IO.Compression.ZipFile]::OpenRead($PackageFile)
try {
    $entry = $archive.Entries | Where-Object FullName -Like '*.nuspec' | Select-Object -First 1
    $reader = [IO.StreamReader]::new($entry.Open())
    try { [xml]$manifest = $reader.ReadToEnd() } finally { $reader.Dispose() }
} finally { $archive.Dispose() }
$id = [Security.SecurityElement]::Escape($manifest.package.metadata.id)
$version = [Security.SecurityElement]::Escape($manifest.package.metadata.version)
if ($id -ne 'Bonsai.OEconnect') { throw 'Expected a Bonsai.OEconnect package.' }
$ridProperty = ''
if ($TargetFramework -eq 'net472') {
    $rid = [Runtime.InteropServices.RuntimeInformation]::RuntimeIdentifier
    $ridProperty = "<RuntimeIdentifier>$rid</RuntimeIdentifier>"
}
@"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>$TargetFramework</TargetFramework><OutputType>Exe</OutputType>
    <LangVersion>11</LangVersion><AssemblyName>Bonsai.OEconnect.Tests</AssemblyName>
    <NoWarn>NU1701</NoWarn>$ridProperty
  </PropertyGroup>
  <ItemGroup><PackageReference Include="$id" Version="$version" /></ItemGroup>
</Project>
"@ | Set-Content -LiteralPath (Join-Path $OutputDirectory 'Consumer.csproj') -Encoding utf8
@'
using System;
using System.Runtime.InteropServices;
using Bonsai.OEconnect.Interop;
internal static class Consumer
{
    static void Main()
    {
        var header = new OecFrameHeader();
        NativeMethods.FrameInit(ref header, OecStreams.RawBlock, 0, 123, 456, 0);
        if (NativeMethods.FrameValidate(header) != OecStatus.Ok || header.VersionMinor != 2)
            throw new Exception("Packaged native protocol did not load correctly");
        var size = NativeMethods.RegionSize(64, 4, 64, 4, 64, 4);
        var memory = Marshal.AllocHGlobal(checked((int)size.ToUInt64()));
        try {
            if (NativeMethods.RegionInit(memory, size, 64, 4, 64, 4, 64, 4) != OecStatus.Ok ||
                NativeMethods.RegionGetHeartbeat(memory) != 0)
                throw new Exception("New native heartbeat API is missing or incompatible");
        } finally { Marshal.FreeHGlobal(memory); }
        var vector = Marshal.StringToHGlobalAnsi("123456789");
        try {
            if (NativeMethods.Crc16(vector, (UIntPtr)9) != 0x29B1)
                throw new Exception("Packaged CRC implementation is incompatible");
        } finally { Marshal.FreeHGlobal(vector); }
        Console.WriteLine("PASS packaged consumer: " + RuntimeInformation.FrameworkDescription +
                          "; native protocol 1.2 and heartbeat API loaded from NuGet assets");
    }
}
'@ | Set-Content -LiteralPath (Join-Path $OutputDirectory 'Program.cs') -Encoding utf8
$globalPackages = (& $Dotnet nuget locals global-packages --list) -replace '^global-packages:\s*',''
$feedPath = [Security.SecurityElement]::Escape((Join-Path $OutputDirectory 'feed'))
$cachePath = [Security.SecurityElement]::Escape($globalPackages.Trim())
@"
<configuration><packageSources><clear />
<add key="built" value="$feedPath" />
<add key="cached" value="$cachePath" />
<add key="nuget" value="https://api.nuget.org/v3/index.json" />
</packageSources></configuration>
"@ | Set-Content -LiteralPath (Join-Path $OutputDirectory 'NuGet.Config') -Encoding utf8
& $Dotnet restore (Join-Path $OutputDirectory 'Consumer.csproj') --packages (Join-Path $OutputDirectory 'packages') `
    --configfile (Join-Path $OutputDirectory 'NuGet.Config') `
    -p:NuGetAudit=false > (Join-Path $OutputDirectory 'restore.log') 2>&1
if ($LASTEXITCODE) { throw "Consumer restore failed: $OutputDirectory/restore.log" }
& $Dotnet build (Join-Path $OutputDirectory 'Consumer.csproj') -c Release --no-restore > (Join-Path $OutputDirectory 'build.log') 2>&1
if ($LASTEXITCODE) { throw "Consumer build failed: $OutputDirectory/build.log" }
if ($TargetFramework -eq 'net472') {
    & (Join-Path $OutputDirectory "bin/Release/net472/$rid/Bonsai.OEconnect.Tests.exe")
} else {
    & $Dotnet (Join-Path $OutputDirectory 'bin/Release/net10.0/Bonsai.OEconnect.Tests.dll')
}
if ($LASTEXITCODE) { throw "Packaged native consumer failed; evidence: $OutputDirectory" }
Write-Host "Packaged consumer evidence: $OutputDirectory"
