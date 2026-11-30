# Builds DdoddoConvert into %LOCALAPPDATA%\DdoddoConvert.build (outside OneDrive).
#   powershell -ExecutionPolicy Bypass -File build.ps1            # app, framework-dependent (needs .NET 10 Desktop Runtime)
#   powershell -ExecutionPolicy Bypass -File build.ps1 -Test      # also run the conversion tests (needs Microsoft Office)
#   powershell -ExecutionPolicy Bypass -File build.ps1 -Package   # release files: setup .exe (auto update uses it) + portable zip
# (Messages are in English: Windows PowerShell 5.1 reads BOM-less scripts as ANSI.)
param([switch]$Test, [switch]$Package)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$base = Join-Path $env:LOCALAPPDATA 'DdoddoConvert.build'
$out = Join-Path $base 'out'

dotnet publish "$root\src\DdoddoConvert.App\DdoddoConvert.App.csproj" -c Release -r win-x64 --self-contained false -o $out -nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'App build failed' }
"Build done: $out"

if ($Test) {
    dotnet test "$root\tests\DdoddoConvert.Tests" -nologo
    if ($LASTEXITCODE -ne 0) { throw 'Tests failed' }
}

if ($Package) {
    $ver = ([xml](Get-Content "$root\Directory.Build.props")).Project.PropertyGroup.Version
    $pkg = Join-Path $base "package\DdoddoConvert"
    if (Test-Path $pkg) { Remove-Item -Recurse -Force $pkg }
    dotnet publish "$root\src\DdoddoConvert.App\DdoddoConvert.App.csproj" -c Release -r win-x64 --self-contained true `
        -p:PublishReadyToRun=true -o $pkg -nologo -v q
    if ($LASTEXITCODE -ne 0) { throw 'Package build failed' }
    Copy-Item "$root\LICENSE.txt", "$root\THIRD-PARTY-NOTICES.txt" $pkg
    # Drop debug symbols from the release folder.
    Get-ChildItem $pkg -Filter *.pdb | Remove-Item
    $zip = Join-Path $base "DdoddoConvert-$ver-win-x64.zip"
    if (Test-Path $zip) { Remove-Item $zip }
    Compress-Archive -Path $pkg -DestinationPath $zip
    "Package: $zip ($([math]::Round((Get-Item $zip).Length / 1MB, 1)) MB)"

    $iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe") |
            Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $iscc) { throw 'Inno Setup 6 not found (winget install JRSoftware.InnoSetup).' }
    $fileVer = ($ver -split '-')[0]
    & $iscc /Q "/DAppVersion=$ver" "/DFileVersion=$fileVer" "/DSourceDir=$pkg" "/DOutputDir=$base" "$root\installer\DdoddoConvert.iss"
    if ($LASTEXITCODE -ne 0) { throw 'Installer build failed' }
    $setup = Join-Path $base "DdoddoConvert-$ver-setup.exe"
    "Installer: $setup ($([math]::Round((Get-Item $setup).Length / 1MB, 1)) MB)"
}
