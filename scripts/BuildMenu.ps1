[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Publish,
    [Parameter(Mandatory)][ValidateSet('win-x64','win-arm64')][string]$Runtime
)
$ErrorActionPreference='Stop'
$source=(Resolve-Path -LiteralPath "$PSScriptRoot/../src/AppIsle.Menu").ProviderPath
$publishRoot=(Resolve-Path -LiteralPath $Publish).ProviderPath
$output=Join-Path (Split-Path -Parent $publishRoot) "menu-$Runtime"
$arch=if($Runtime -eq 'win-arm64'){'arm64'}else{'amd64'}
$vswhere=Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs=& $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if(!$vs){throw 'The Windows release runner needs MSVC with x64 and ARM64 tools.'}
& "$vs/Common7/Tools/Launch-VsDevShell.ps1" -Arch $arch -HostArch amd64 -SkipAutomaticLocation
[IO.Directory]::CreateDirectory("$output/identity/Assets") | Out-Null
Push-Location -LiteralPath $output
try {
    $options=@('/nologo','/std:c++17','/EHsc','/O2','/MT','/utf-8','/DUNICODE','/D_UNICODE','/guard:cf')
    & cl.exe @options /LD "$source/Command.cpp" /Fe:AppIsle.Menu.dll /link /EXPORT:DllCanUnloadNow /EXPORT:DllGetClassObject shell32.lib shlwapi.lib ole32.lib uuid.lib
    if($LASTEXITCODE){throw 'Menu DLL failed to compile'}
    & cl.exe @options "$source/MenuHost.cpp" /Fe:AppIsle.MenuHost.exe /link /SUBSYSTEM:WINDOWS /MANIFEST:EMBED "/MANIFESTINPUT:$source/MenuHost.manifest" shell32.lib ole32.lib uuid.lib
    if($LASTEXITCODE){throw 'Menu identity host failed to compile'}
    if($Runtime -eq 'win-x64'){
        $probe=Start-Process -FilePath "$output/AppIsle.MenuHost.exe" -ArgumentList '--self-test' -WindowStyle Hidden -PassThru -Wait
        if($probe.ExitCode -ne 0){throw 'IExplorerCommand class factory, title or file filtering check failed'}
    }
    Copy-Item -LiteralPath "$source/AppxManifest.xml" -Destination identity
    Copy-Item -LiteralPath "$publishRoot/Assets/AppIsle.png" -Destination identity/Assets
    # Validate a staging layout with the external files present, then pack only the identity.
    [IO.Directory]::CreateDirectory("$output/validation") | Out-Null
    Copy-Item -Path 'identity/*' -Destination validation -Recurse -Force
    foreach($name in 'AppIsle.MenuHost.exe','AppIsle.Menu.dll'){
        Copy-Item -LiteralPath $name -Destination validation
    }
    & makeappx.exe pack /o /d validation /p validation.msix
    if($LASTEXITCODE){throw 'Menu manifest validation failed'}
    & makeappx.exe pack /o /nv /d identity /p AppIsle.Menu.msix
    if($LASTEXITCODE){throw 'Sparse identity packaging failed'}
    # Keep the unsigned sparse package and its binaries outside the distributed Velopack payload.
}
finally {Pop-Location}
