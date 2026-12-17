[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+(-preview\.\d+)?$')][string]$Version,
    [ValidateSet('win-x64','win-arm64')][string]$Runtime = 'win-x64',
    [switch]$NoRestore,
    [switch]$BuildExplorerMenu
)
$ErrorActionPreference = 'Stop'
Push-Location (Split-Path -Parent $PSScriptRoot)
try {
    $publish = "artifacts/publish/$Version/$Runtime"
    $output = "artifacts/release/$Version/$Runtime"
    if (Test-Path -LiteralPath $output) { throw "Choose a fresh version. Output already exists: $output" }
    $restoreOptions = @()
    if ($NoRestore) { $restoreOptions += '--no-restore' }
    dotnet publish src/AppIsle/AppIsle.csproj -c Release -r $Runtime --self-contained true -p:Version=$Version -p:DebugType=None -m:1 -p:UseSharedCompilation=false -o $publish @restoreOptions
    if ($LASTEXITCODE) { throw 'Publish failed' }
    foreach ($resource in 'AppIsle.exe','App.xbf','MainWindow.xbf','AppIsle.pri','Assets/AppIsle.ico','Assets/AppIsle.png') {
        if (!(Test-Path -LiteralPath "$publish/$resource" -PathType Leaf)) { throw "Missing WinUI resource $resource" }
    }
    if($env:GITHUB_ACTIONS -eq 'true' -or $BuildExplorerMenu) {
        # Keep the Visual Studio build environment local to this process.
        & pwsh -NoProfile -File "$PSScriptRoot/BuildMenu.ps1" -Publish $publish -Runtime $Runtime
        if($LASTEXITCODE){throw 'Explorer integration build failed'}
    }
    $vpkOptions = @(
        'pack', '--packId', 'AppIsle', '--packTitle', 'AppIsle', '--packAuthors', 'xrf64668',
        '--packVersion', $Version, '--packDir', $publish, '--mainExe', 'AppIsle.exe',
        '--icon', 'src/AppIsle/Assets/AppIsle.ico', '--runtime', $Runtime,
        '--channel', $Runtime, '--outputDir', $output, '--shortcuts', 'StartMenuRoot'
    )
    dotnet vpk @vpkOptions
    if ($LASTEXITCODE) { throw 'Packaging failed' }
    $files = Get-ChildItem -LiteralPath $output -File
    foreach ($pattern in '*Setup.exe','*Portable.zip','*-full.nupkg',"releases.$Runtime.json") {
        if (!($files.Name -like $pattern)) { throw "Missing release asset $pattern" }
    }
    $files | Sort-Object Name | ForEach-Object {
        $hash = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        "$hash  $($_.Name)"
    } | Set-Content -LiteralPath "$output/SHA256-$Runtime.txt" -Encoding ascii
}
finally {
    Pop-Location
}
