[CmdletBinding()]
param([Parameter(Mandatory)][string]$GuiDirectory)
$ErrorActionPreference = 'Stop'
$gui = (Resolve-Path -LiteralPath $GuiDirectory).Path
$source = Join-Path $gui 'Source/Audio/AudioComponent.cpp'
$header = Join-Path $gui 'Source/Audio/OecSoftwareAudioDevice.h'
$original = [IO.File]::ReadAllBytes($source)
$text = [IO.File]::ReadAllText($source)
if (Test-Path -LiteralPath $header) { throw 'Refusing to overwrite an existing test device header.' }
$include = '#include "AudioComponent.h"'
$marker = '    AccessClass::setAudioComponent (this);'
if (!$text.Contains($include) -or !$text.Contains($marker)) { throw 'Unexpected host audio initialization; review test injection.' }
try {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'SoftwareAudioDevice.h') -Destination $header
    $text = $text.Replace($include, $include + "`n" + '#include "OecSoftwareAudioDevice.h"')
    $registration = @'
    if (juce::SystemStats::getEnvironmentVariable("OEC_TEST_SOFTWARE_AUDIO", {}) == "1") {
        deviceManager.addAudioDeviceType(std::make_unique<OecSoftwareAudioDeviceType>());
        deviceManager.setCurrentAudioDeviceType("OEconnect software clock", false);
    }
'@
    $text = $text.Replace($marker, $marker + "`n" + $registration)
    [IO.File]::WriteAllText($source, $text, [Text.UTF8Encoding]::new($false))
    cmake --build (Join-Path $gui 'Build') --config Release --target open-ephys --parallel
    if ($LASTEXITCODE) { throw 'Software-clock test host build failed.' }
} finally {
    [IO.File]::WriteAllBytes($source, $original)
    if (Test-Path -LiteralPath $header) { Remove-Item -LiteralPath $header }
}
Write-Host 'Built an opt-in software-clock test host; original host sources restored.'
