<#
  Installs NEXUS, uses it, upgrades it and removes it again. Meant for throwaway machines (see .github/workflows/build.yml):
  it presses keys, takes screenshots of the whole screen and deletes the NEXUS settings at the end.
#>
param([Parameter(Mandatory)][string]$Setup, [string]$Out = 'result', [string]$Culture)
$ErrorActionPreference = 'Stop'
if (-not $env:CI) { throw 'This is for throwaway machines only.' }

$Out = (New-Item -ItemType Directory -Force $Out).FullName
$app = Join-Path $env:LOCALAPPDATA 'Programs\NEXUS'
$exe = Join-Path $app 'NEXUS.exe'
$data = Join-Path $env:LOCALAPPDATA 'NEXUS'
$log = Join-Path $data 'logs\nexus.log'
$startMenu = Join-Path ([Environment]::GetFolderPath('Programs')) 'NEXUS.lnk'
$desktop = Join-Path ([Environment]::GetFolderPath('Desktop')) 'NEXUS.lnk'
$script:failed = 0

Add-Type -AssemblyName System.Windows.Forms, System.Drawing, UIAutomationClient, UIAutomationTypes

function Check([string]$what, [bool]$ok, [string]$detail = '') {
    if (-not $ok) { $script:failed++ }
    Write-Host ('{0}  {1}  {2}' -f $(if ($ok) { 'ok  ' } else { 'FAIL' }), $what, $detail)
}
function Wait-Until([scriptblock]$test, [int]$seconds) {
    $end = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $end) { if (& $test) { return $true }; Start-Sleep -Milliseconds 250 }
    return $false
}
function Save-Screen([string]$name) {
    $b = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
    $image = New-Object System.Drawing.Bitmap $b.Width, $b.Height
    $g = [System.Drawing.Graphics]::FromImage($image)
    $g.CopyFromScreen($b.Location, [System.Drawing.Point]::Empty, $b.Size)
    $image.Save((Join-Path $Out "$name.png")); $g.Dispose(); $image.Dispose()
}
function Get-Window([string]$title) {
    $byName = New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::NameProperty), $title
    [System.Windows.Automation.AutomationElement]::RootElement.FindFirst('Children', $byName)
}
function Get-Names($window, $type) {
    $byType = New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::ControlTypeProperty), $type
    @($window.FindAll('Descendants', $byType) | ForEach-Object { $_.Current.Name })
}
Add-Type -Namespace Native -Name Win -MemberDefinition @'
[DllImport("user32.dll")] public static extern bool SystemParametersInfo(uint action, int param, System.IntPtr value, uint flags);
[DllImport("user32.dll")] public static extern uint GetDpiForWindow(System.IntPtr window);
[DllImport("user32.dll")] public static extern bool MoveWindow(System.IntPtr window, int x, int y, int width, int height, bool repaint);
[DllImport("user32.dll")] public static extern bool GetWindowRect(System.IntPtr window, out Rect rect);
[DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(System.IntPtr context);
public struct Rect { public int Left, Top, Right, Bottom; }
'@
[void][Native.Win]::SetProcessDpiAwarenessContext([IntPtr]-4)

function Read-Log { if (Test-Path $log) { Get-Content $log -Encoding UTF8 } }
function Invoke-Setup([string]$name) {
    $p = Start-Process $Setup "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART `"/LOG=$Out\$name.log`"" -PassThru -Wait
    Check "$name exits with 0" ($p.ExitCode -eq 0) "exit $($p.ExitCode)"
}

$os = Get-CimInstance Win32_OperatingSystem
"$($os.Caption) $($os.Version), $env:PROCESSOR_ARCHITECTURE, screen $([System.Windows.Forms.Screen]::PrimaryScreen.Bounds.Size)"
if ($Culture) { Set-Culture $Culture; "Region: $Culture" }

# A machine nobody has signed in to before may cover everything with "Choose privacy settings for your device", and its open
# Start menu takes what is typed and opens the app by itself, which would look like a success.
function Clear-Way {
    Get-Process WWAHost, CloudExperienceHost, StartMenuExperienceHost, SearchHost, SearchApp -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep 1
}
Clear-Way

Invoke-Setup 'install'
Check 'program is there' (Test-Path $exe)
Check 'Start Menu shortcut' (Test-Path $startMenu)
Check 'desktop shortcut' (Test-Path $desktop)

Start-Process $exe
Check 'finds apps' (Wait-Until { (Read-Log) -match 'Scan .*total [1-9]' } 90) ((Read-Log) -match 'Scan |Started' -join ' / ')
Check 'window appears' (Wait-Until { Get-Window 'NEXUS' } 30)
Start-Sleep 4
Save-Screen '1-home'
$main = Get-Window 'NEXUS'
if ($main) { Get-Names $main ([System.Windows.Automation.ControlType]::ListItem) | Set-Content "$Out\apps.txt" -Encoding UTF8 }

Start-Process $exe '--settings'; Start-Sleep 3; Save-Screen '2-settings'

# The way everybody will use it: call the search, type, Enter.
Clear-Way
[System.Windows.Forms.SendKeys]::SendWait('% ') # Alt+Space
Check 'Alt+Space opens quick search' (Wait-Until { Get-Window 'NEXUS quick search' } 15)
Start-Sleep 1
[System.Windows.Forms.SendKeys]::SendWait('charmap'); Start-Sleep 2; Save-Screen '3-search'
[System.Windows.Forms.SendKeys]::SendWait('{ENTER}')
Check 'Enter opens the app' (Wait-Until { Get-Process charmap -ErrorAction SilentlyContinue } 15)
$library = Join-Path $data 'library.json'
Check 'and it was NEXUS that opened it' (Wait-Until { (Test-Path $library) -and (Get-Content $library -Raw) -match '"launchCount":\s*1' } 15)
Get-Process charmap -ErrorAction SilentlyContinue | Stop-Process -Force

$p = Get-Process NEXUS -ErrorAction SilentlyContinue
Check 'still running' ($null -ne $p) "$([int]($p.WorkingSet64 / 1MB)) MB"
Check 'nothing went wrong in the log' (-not ((Read-Log) -match ' ERR ')) ((Read-Log) -match ' ERR ' -join ' / ')

Invoke-Setup 'upgrade'
Check 'upgrade closed the running copy' (-not (Get-Process NEXUS -ErrorAction SilentlyContinue))
Check 'settings survive an upgrade' (Test-Path (Join-Path $data 'settings.json'))
Start-Process $exe
Check 'starts again after the upgrade' (Wait-Until { @((Read-Log) -match 'Started in').Count -ge 2 } 60)
Start-Sleep 3; Save-Screen '4-second-start'

# What many people have and this machine does not: a contrast theme, a light theme with Windows colours, and a laptop's 150 % scaling.
$themes = "$env:SystemRoot\Resources\Ease of Access Themes"
$white = Join-Path $themes 'hcwhite.theme'
if (Test-Path $white) {
    Start-Process $white; Start-Sleep 6
    Get-Process SystemSettings, ApplicationFrameHost -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Process $exe '--settings'; Start-Sleep 3; Save-Screen '5-contrast'
    [System.Windows.Forms.SendKeys]::SendWait('% '); Start-Sleep 2
    [System.Windows.Forms.SendKeys]::SendWait('co'); Start-Sleep 2; Save-Screen '5-contrast-search'
    [System.Windows.Forms.SendKeys]::SendWait('{ESC}'); Start-Sleep 1
    Start-Process "$env:SystemRoot\Resources\Themes\aero.theme"; Start-Sleep 6
    Get-Process SystemSettings, ApplicationFrameHost -ErrorAction SilentlyContinue | Stop-Process -Force
}
if (Get-Command Set-DisplayResolution -ErrorAction SilentlyContinue) { try { Set-DisplayResolution 1920 1080 -Force } catch { "Resolution: $_" } }
Start-Sleep 2
[void][Native.Win]::SystemParametersInfo(0x9F, 2, [IntPtr]::Zero, 1) # two steps above the recommended scaling
Start-Sleep 4
Start-Process $exe; Start-Sleep 3
$window = Get-Process NEXUS -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty MainWindowHandle
if ($window) {
    $dpi = [Native.Win]::GetDpiForWindow($window)
    "Scaling: $($dpi / 96 * 100) %, screen $([System.Windows.Forms.Screen]::PrimaryScreen.Bounds.Size)"
    Save-Screen '6-scaled'
    $rect = New-Object Native.Win+Rect
    [void][Native.Win]::MoveWindow($window, 20, 20, 100, 100, $true); Start-Sleep 1
    [void][Native.Win]::GetWindowRect($window, [ref]$rect)
    $size = "$($rect.Right - $rect.Left) x $($rect.Bottom - $rect.Top)"
    Check 'smallest window grows with the scaling' (($rect.Right - $rect.Left) -ge [Math]::Min(620 * $dpi / 96, 1000) - 20) $size
    Save-Screen '7-smallest'
}
Check 'nothing went wrong after that either' (-not ((Read-Log) -match ' ERR ')) ((Read-Log) -match ' ERR ' -join ' / ')
Copy-Item $log "$Out\nexus.log"

$p = Start-Process (Join-Path $app 'unins000.exe') '/VERYSILENT /SUPPRESSMSGBOXES' -PassThru -Wait
Check 'uninstall leaves no program files' (Wait-Until { -not (Test-Path $app) } 20)
Check 'uninstall removes the shortcuts' (-not (Test-Path $startMenu) -and -not (Test-Path $desktop))
Remove-Item $data -Recurse -Force -ErrorAction SilentlyContinue

if ($failed) { throw "$failed checks failed" }
'Everything works.'
