# What the trials on throwaway machines share. They set $Setup and $Out first.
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
function Invoke-Setup([string]$name, [string]$file = $Setup) {
    $p = Start-Process $file "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART `"/LOG=$Out\$name.log`"" -PassThru -Wait
    Check "$name exits with 0" ($p.ExitCode -eq 0) "exit $($p.ExitCode)"
}

$os = Get-CimInstance Win32_OperatingSystem
"$($os.Caption) $($os.Version), $env:PROCESSOR_ARCHITECTURE, screen $([System.Windows.Forms.Screen]::PrimaryScreen.Bounds.Size)"

# The agent of GitHub on the ARM machines asks for the Linux subsystem every 90 seconds, with or without NEXUS. Windows answers
# with a window that offers to install it, and that window takes the keys. Here wsl.exe does nothing instead.
$wsl = 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\wsl.exe'
if (-not (Test-Path $wsl)) { New-Item $wsl | Out-Null }
Set-ItemProperty $wsl Debugger "$env:SystemRoot\System32\systray.exe"
Get-Process wsl -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue

# A machine nobody has signed in to before may cover everything with "Choose privacy settings for your device", and its open
# Start menu takes what is typed and opens the app by itself, which would look like a success.
function Clear-Way {
    Get-Process WWAHost, CloudExperienceHost, StartMenuExperienceHost, SearchHost, SearchApp -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep 1
}
