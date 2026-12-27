<#
  Builds NaRa.
    .\build.ps1            compile, run the tests, publish to dist\app
    .\build.ps1 -Installer the same, then make dist\NaRa-Setup-<version>.exe (needs Inno Setup 6)
    .\build.ps1 -Run       compile and start a debug build
    .\build.ps1 -SkipTests leave the tests out
    .\build.ps1 -Version 9.9.9  with another version number, to try an update
#>
param([switch]$Installer, [switch]$Run, [switch]$SkipTests, [string]$Version)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'; $env:DOTNET_NOLOGO = '1'

# A .NET 10 SDK on PATH, or the private copy in %USERPROFILE%\.dotnet.
$dotnet = @((Join-Path $env:USERPROFILE '.dotnet\dotnet.exe'), (Get-Command dotnet -ErrorAction SilentlyContinue).Source) |
    Where-Object { $_ -and (Test-Path $_) -and ((& $_ --list-sdks) -match '^10\.') } | Select-Object -First 1
if (-not $dotnet) { throw 'No .NET 10 SDK found. Get it from https://dotnet.microsoft.com/download/dotnet/10.0' }
$env:DOTNET_ROOT = Split-Path $dotnet

function Invoke-Dotnet { & $dotnet @args; if ($LASTEXITCODE) { throw "dotnet $($args[0]) failed" } }

$dist = if ($env:NEXUS_DIST) { $env:NEXUS_DIST } else { Join-Path $env:USERPROFILE '.nexus-build\dist' }
$app = Join-Path $dist 'app'
if (-not $Version) { $Version = ([xml](Get-Content Directory.Build.props)).Project.PropertyGroup.Version | Select-Object -First 1 }

if ($Run) {
    Invoke-Dotnet build src\Nexus.App\Nexus.App.csproj -c Debug -v minimal
    $artifacts = if ($env:NEXUS_ARTIFACTS) { $env:NEXUS_ARTIFACTS } else { Join-Path $env:USERPROFILE '.nexus-build\artifacts' }
    Start-Process (Join-Path $artifacts 'bin\Nexus.App\debug_win-x64\NaRa.exe')
    return
}

if (-not $SkipTests) { Invoke-Dotnet test tests\Nexus.Tests\Nexus.Tests.csproj -v minimal }

# A copy started from this folder keeps its files locked. An installed NaRa lives elsewhere and is left alone.
Get-Process NaRa -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith("$app\", 'OrdinalIgnoreCase') } |
    ForEach-Object { Stop-Process -Id $_.Id -Force -Confirm:$false; $_.WaitForExit(5000) | Out-Null }
if (Test-Path $app) { Remove-Item $app -Recurse -Force }
Invoke-Dotnet publish src\Nexus.App\Nexus.App.csproj -c Release -v minimal -o $app "-p:Version=$Version"
Copy-Item THIRD-PARTY-NOTICES.txt $app
Copy-Item LICENSE (Join-Path $app 'LICENSE.txt')
# The installer of the next version reads this to know which files in the folder are ours to remove.
$root = (Get-Item $app).FullName
$files = Get-ChildItem $root -Recurse -File | ForEach-Object { $_.FullName.Substring($root.Length + 1) }
Set-Content (Join-Path $root 'nexus-files.txt') $files -Encoding ASCII
"Published to $app"

if ($Installer) {
    $iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe") |
        Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $iscc) { throw 'Inno Setup 6 is needed for the installer: https://jrsoftware.org/isdl.php' }
    & $iscc /Qp "/DAppVersion=$version" "/DSourceDir=$app" "/DOutputDir=$dist" installer\nara.iss
    if ($LASTEXITCODE) { throw 'The installer did not build' }
    "Installer: $(Join-Path $dist "NaRa-Setup-$version.exe")"
}
