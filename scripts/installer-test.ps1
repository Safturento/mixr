# End-to-end test of the setup program on a clean Windows machine. It runs in CI only: it installs and
# removes mixr for the current user, rewrites that user's Run keys and deletes %LOCALAPPDATA%\mixr.
#
#   scripts/installer-test.ps1 -SetupA a\mixr-setup.exe -VersionA 0.1.5 -SetupB b\mixr-setup.exe -VersionB 0.2.5
#
# Version B must be higher than version A. A local web server serves B as the update feed, so mixr
# A finds it, waits for two minutes of silence, runs setup B and comes back as B. The test needs about
# ten minutes and writes screenshots of the wizard and the setup logs to -OutputDir.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$SetupA,
    [Parameter(Mandatory)][string]$VersionA,
    [Parameter(Mandatory)][string]$SetupB,
    [Parameter(Mandatory)][string]$VersionB,
    [string]$OutputDir = (Join-Path (Split-Path $PSScriptRoot -Parent) 'artifacts\installer-test'),
    [int]$UpdateTimeoutSeconds = 420
)

if (-not $env:CI) {
    throw 'installer-test.ps1 installs and removes mixr and rewrites the Run keys of the current user. It runs only when the CI variable is set.'
}

$ErrorActionPreference = 'Stop'
$SetupA = (Resolve-Path $SetupA).Path
$SetupB = (Resolve-Path $SetupB).Path
New-Item -ItemType Directory -Force $OutputDir | Out-Null
$OutputDir = (Resolve-Path $OutputDir).Path

$appDir = Join-Path $env:LOCALAPPDATA 'Programs\mixr'
$binDir = Join-Path $appDir 'bin'
$appExe = Join-Path $binDir 'mixr.exe'
$dataDir = Join-Path $env:LOCALAPPDATA 'mixr'
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$uninstallKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{EC32169C-0B91-42B9-B1F9-7CA5154FE8EA}_is1'
$themeKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize'
$startMenuLink = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\mixr.lnk'
$expectedRun = '"' + $appExe + '" --tray'
$parkedFile = Join-Path $dataDir 'parked.json'

Add-Type -AssemblyName System.Windows.Forms, System.Drawing, Microsoft.VisualBasic
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class MixrTestWin
{
    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr window, out RECT rect);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr window, int command);
}
'@

# ---- helpers ----

function Step([string]$What) { Write-Host ""; Write-Host "=== $What" -ForegroundColor Cyan }

function Assert([bool]$Condition, [string]$What) {
    if (-not $Condition) { throw "ASSERT FAILED: $What" }
    Write-Host "ok  $What"
}

function Wait-Until([int]$Seconds, [string]$What, [scriptblock]$Condition) {
    $deadline = (Get-Date).AddSeconds($Seconds)
    while ((Get-Date) -lt $deadline) {
        try { $result = & $Condition } catch { $result = $null }
        if ($result) { return $result }
        Start-Sleep -Seconds 1
    }
    throw "Timed out after $Seconds s waiting for $What."
}

function Write-Utf8([string]$Path, [string]$Text) {
    [System.IO.File]::WriteAllText($Path, $Text, (New-Object System.Text.UTF8Encoding $false))
}

function Get-MixrProcesses { @(Get-CimInstance Win32_Process -Filter "Name = 'mixr.exe'") }
function Get-Guards { @(Get-MixrProcesses | Where-Object { $_.CommandLine -match '--guard' }) }
function Get-Apps { @(Get-MixrProcesses | Where-Object { $_.CommandLine -notmatch '--guard' }) }

function Get-RunValue([string]$Name) { (Get-ItemProperty -Path $runKey -ErrorAction SilentlyContinue).$Name }

function Get-ExeVersion([string]$Exe) {
    $file = (Get-Item $Exe).VersionInfo.FileVersion
    return $file -replace '^(\d+\.\d+\.\d+).*', '$1'
}

function Stop-Mixr { Get-Process -Name mixr -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue }

# Start-Process -Wait also waits for the mixr that setup leaves running.
function Invoke-AndWait([string]$Exe, [string[]]$Arguments) {
    $process = Start-Process -FilePath $Exe -ArgumentList $Arguments -PassThru
    $null = $process.Handle # without this, ExitCode stays empty
    if (-not $process.WaitForExit(180000)) { throw "$(Split-Path $Exe -Leaf) did not end within 3 minutes" }
    return $process.ExitCode
}

function Invoke-Setup([string]$Exe, [string[]]$Extra, [string]$LogName) {
    $log = Join-Path $OutputDir $LogName
    $arguments = @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/SP-', "/LOG=`"$log`"") + $Extra
    Write-Host "> $(Split-Path $Exe -Leaf) $($arguments -join ' ')"
    return Invoke-AndWait $Exe $arguments
}

# The uninstaller copies itself to a temporary file and starts that, so the first process ends at once.
function Invoke-Uninstall([string]$LogName) {
    $log = Join-Path $OutputDir $LogName
    $arguments = @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/LOG=`"$log`"")
    Write-Host "> unins000.exe $($arguments -join ' ')"
    $code = Invoke-AndWait (Join-Path $appDir 'unins000.exe') $arguments
    Wait-Until 120 'the uninstaller to end' { -not (Get-Process | Where-Object { $_.ProcessName -match '^_?unins' }) } | Out-Null
    return $code
}

function Assert-QuitEventClear {
    $handle = $null
    if ([System.Threading.EventWaitHandle]::TryOpenExisting('Local\mixr-quit', [ref]$handle)) {
        try { Assert (-not $handle.WaitOne(0)) 'the quit event is not left set' } finally { $handle.Dispose() }
    }
    else {
        Write-Host 'ok  the quit event does not exist'
    }
}

function Start-MixrTray {
    Start-Process -FilePath $appExe -ArgumentList '--tray' | Out-Null
    Wait-Until 30 'mixr to start' { Get-Apps } | Out-Null
    Start-Sleep -Seconds 5
    Assert (@(Get-Apps).Count -ge 1) 'mixr is still running 5 s after it started'
}

function Remove-Installed {
    Stop-Mixr
    if (Test-Path (Join-Path $appDir 'unins000.exe')) { Invoke-Uninstall 'cleanup-uninstall.log' | Out-Null }
    Stop-Mixr
    foreach ($path in $appDir, $dataDir) { if (Test-Path $path) { Remove-Item $path -Recurse -Force -ErrorAction SilentlyContinue } }
    Remove-ItemProperty -Path $runKey -Name 'mixr', 'mixr recovery' -ErrorAction SilentlyContinue
}

function Show-Diagnostics {
    Write-Host '::group::diagnostics'
    foreach ($log in (Get-ChildItem $OutputDir -Filter *.log -ErrorAction SilentlyContinue)) {
        Write-Host "--- $($log.Name) (last 40 lines)"
        Get-Content $log.FullName -Tail 40 -ErrorAction SilentlyContinue
    }
    foreach ($name in 'mixr.log', 'update.log') {
        $path = Join-Path $dataDir $name
        if (Test-Path $path) { Write-Host "--- $path (last 40 lines)"; Get-Content $path -Tail 40 }
    }
    if (Test-Path $dataDir) { Write-Host '--- data folder'; Get-ChildItem $dataDir -Recurse -Force | ForEach-Object { $_.FullName } }
    Write-Host "--- mixr processes"; Get-MixrProcesses | ForEach-Object { "$($_.ProcessId) $($_.CommandLine)" }
    Write-Host "--- Run values"; Get-ItemProperty -Path $runKey | Format-List | Out-String | Write-Host
    Write-Host '::endgroup::'
}

# ---- screenshots of the wizard ----

function Get-WizardWindow { Get-Process | Where-Object { $_.MainWindowTitle -like 'Setup - mixr*' } | Select-Object -First 1 }

function Save-WizardWindow([string]$Name) {
    $process = Get-WizardWindow
    if (-not $process) { throw 'the wizard window is not there' }
    [MixrTestWin]::ShowWindow($process.MainWindowHandle, 9) | Out-Null
    [MixrTestWin]::SetForegroundWindow($process.MainWindowHandle) | Out-Null
    Start-Sleep -Milliseconds 800
    $rect = New-Object MixrTestWin+RECT
    [MixrTestWin]::GetWindowRect($process.MainWindowHandle, [ref]$rect) | Out-Null
    $bitmap = New-Object System.Drawing.Bitmap ($rect.Right - $rect.Left), ($rect.Bottom - $rect.Top)
    try {
        $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
        try { $graphics.CopyFromScreen($rect.Left, $rect.Top, 0, 0, $bitmap.Size) } finally { $graphics.Dispose() }
        $bitmap.Save((Join-Path $OutputDir $Name), [System.Drawing.Imaging.ImageFormat]::Png)
    }
    finally { $bitmap.Dispose() }
    Write-Host "screenshot $Name"
}

function Send-Keys([string]$Keys) {
    [System.Windows.Forms.SendKeys]::SendWait($Keys)
    Start-Sleep -Seconds 1
}

function Set-DarkMode([bool]$Dark) {
    if (-not (Test-Path $themeKey)) { New-Item -Path $themeKey -Force | Out-Null }
    $value = if ($Dark) { 0 } else { 1 }
    foreach ($name in 'AppsUseLightTheme', 'SystemUsesLightTheme') {
        Set-ItemProperty -Path $themeKey -Name $name -Value $value -Type DWord
    }
}

# Walks through the wizard with the keyboard and saves each page. A problem here is a warning, not a failure:
# the screenshots depend on a desktop that a runner may not give us.
function Save-WizardPages([string]$Theme) {
    Step "Wizard screenshots, $Theme mode"
    try {
        Set-DarkMode ($Theme -eq 'dark')
        Start-Process -FilePath $SetupA -ArgumentList "/LOG=`"$(Join-Path $OutputDir "wizard-$Theme.log")`"" | Out-Null
        Wait-Until 90 'the wizard window' { Get-WizardWindow } | Out-Null
        Start-Sleep -Seconds 2
        Save-WizardWindow "wizard-$Theme-1-welcome.png"
        Send-Keys '%n'
        Save-WizardWindow "wizard-$Theme-2-folder.png"
        Send-Keys '%n'
        Save-WizardWindow "wizard-$Theme-3-tasks.png"
        Send-Keys '%n'
        Save-WizardWindow "wizard-$Theme-4-ready.png"
        Send-Keys '%i'
        Wait-Until 180 'the wizard to install' { Test-Path (Join-Path $appDir 'unins000.exe') } | Out-Null
        Start-Sleep -Seconds 3
        Save-WizardWindow "wizard-$Theme-5-finish.png"
        # Space unchecks "Start mixr" when the list has the focus, and presses Finish otherwise.
        Send-Keys ' '
        if (Get-WizardWindow) {
            Save-WizardWindow "wizard-$Theme-6-finish-unchecked.png"
            Send-Keys '%f'
        }
        Wait-Until 30 'the wizard to close' { -not (Get-WizardWindow) } | Out-Null
    }
    catch {
        Write-Host "::warning::Wizard screenshots ($Theme) incomplete: $($_.Exception.Message)"
    }
    finally {
        Get-Process | Where-Object { $_.MainWindowTitle -like 'Setup - mixr*' } | Stop-Process -Force -ErrorAction SilentlyContinue
        Remove-Installed
    }
}

# ---- the update feed ----

function Start-FeedServer([string]$Folder, [int]$Port) {
    Start-Job -ArgumentList $Folder, $Port -ScriptBlock {
        param($Folder, $Port)
        $listener = New-Object System.Net.HttpListener
        $listener.Prefixes.Add("http://127.0.0.1:$Port/")
        $listener.Start()
        while ($listener.IsListening) {
            $context = $listener.GetContext()
            $file = Join-Path $Folder ([System.IO.Path]::GetFileName($context.Request.Url.AbsolutePath))
            if ([System.IO.File]::Exists($file)) {
                $bytes = [System.IO.File]::ReadAllBytes($file)
                if ($file -like '*.json') { $context.Response.ContentType = 'application/json' }
                $context.Response.ContentLength64 = $bytes.Length
                $context.Response.OutputStream.Write($bytes, 0, $bytes.Length)
            }
            else {
                $context.Response.StatusCode = 404
            }
            $context.Response.Close()
        }
    }
}

# ---- the test ----

$feedFolder = Join-Path ([System.IO.Path]::GetTempPath()) 'mixr-feed'
$feedJob = $null
$originalTheme = $null
if (Test-Path $themeKey) { $originalTheme = Get-ItemProperty -Path $themeKey }

try {
    Step 'Clean start'
    Assert (@(Get-MixrProcesses).Count -eq 0) 'no mixr runs on this machine'
    Assert (-not (Test-Path $appDir)) "$appDir does not exist yet"
    Assert (-not (Test-Path $dataDir)) "$dataDir does not exist yet"
    Assert ($null -eq (Get-RunValue 'mixr')) 'there is no Run value yet'

    Save-WizardPages 'light'
    Save-WizardPages 'dark'
    Set-DarkMode $false

    Step 'Feed: version B on a local web server'
    if (Test-Path $feedFolder) { Remove-Item $feedFolder -Recurse -Force }
    New-Item -ItemType Directory $feedFolder | Out-Null
    Copy-Item $SetupB (Join-Path $feedFolder 'mixr-setup.exe')
    $shaB = (Get-FileHash -Algorithm SHA256 $SetupB).Hash.ToLowerInvariant()
    Write-Utf8 (Join-Path $feedFolder 'update.json') ('{{"version":"{0}","sha256":"{1}"}}' -f $VersionB, $shaB)
    $port = Get-Random -Minimum 20000 -Maximum 40000
    $feedJob = Start-FeedServer $feedFolder $port
    $feed = "http://127.0.0.1:$port/update.json"
    Wait-Until 30 'the feed server' {
        try { (Invoke-WebRequest -Uri $feed -UseBasicParsing -TimeoutSec 3).Content -match $shaB } catch { $false }
    } | Out-Null
    $env:MIXR_UPDATE_FEED = $feed
    Write-Host "MIXR_UPDATE_FEED=$feed"

    Step 'A folder with other files is refused'
    $foreign = Join-Path ([System.IO.Path]::GetTempPath()) 'mixr-foreign'
    New-Item -ItemType Directory -Force (Join-Path $foreign 'bin') | Out-Null
    Set-Content (Join-Path $foreign 'bin\mine.txt') 'mine'
    Assert ((Invoke-Setup $SetupA @("/DIR=`"$foreign`"") 'foreign.log') -ne 0) 'setup refuses the folder'
    Assert ((Get-Content (Join-Path $foreign 'bin\mine.txt')) -eq 'mine') 'the files in it are untouched'
    Assert (-not (Test-Path $uninstallKey)) 'nothing was installed'

    Step 'Takeover of a hand-copied install without an uninstaller'
    New-Item -ItemType Directory -Force (Join-Path $appDir 'ui') | Out-Null
    Copy-Item (Join-Path $env:windir 'System32\cmd.exe') (Join-Path $appDir 'mixr.exe')
    Set-Content (Join-Path $appDir 'Stale.dll') 'old'
    Set-Content (Join-Path $appDir 'ui\stale.html') 'old'
    New-Item -Path $runKey -Force | Out-Null
    Set-ItemProperty -Path $runKey -Name 'mixr' -Value $expectedRun
    Assert ((Invoke-Setup $SetupA @() 'takeover.log') -eq 0) 'setup A takes over the folder'
    Assert ((Get-ExeVersion $appExe) -eq $VersionA) "mixr.exe is $VersionA"
    $extra = @(Get-ChildItem $appDir | Where-Object { $_.Name -ne 'bin' -and $_.Name -notlike 'unins000.*' } | ForEach-Object { $_.Name })
    Assert ($extra.Count -eq 0) "nothing of the old copy is left (found: $($extra -join ', '))"
    Assert ((Get-RunValue 'mixr') -ieq $expectedRun) 'a reinstall keeps a Run value that was there'
    Assert ((Invoke-Uninstall 'takeover-uninstall.log') -eq 0) 'the taken-over install uninstalls'
    Assert (-not (Test-Path $appExe)) 'mixr.exe is gone after the uninstall'
    Remove-Item $appDir, $dataDir -Recurse -Force -ErrorAction SilentlyContinue

    Step "First install of A ($VersionA), silent"
    Assert ((Invoke-Setup $SetupA @() 'install-a.log') -eq 0) 'setup A exits with 0'
    Assert (Test-Path $appExe) 'mixr.exe is installed'
    Assert (Test-Path (Join-Path $binDir 'ui')) 'the ui folder is installed'
    Assert (Test-Path (Join-Path $appDir 'unins000.exe')) 'the uninstaller is installed'
    Assert ((Get-ExeVersion $appExe) -eq $VersionA) "mixr.exe is version $VersionA"
    $entry = Get-ItemProperty -LiteralPath $uninstallKey
    Assert ($entry.DisplayName -eq 'mixr' -and $entry.DisplayVersion -eq $VersionA) "the uninstall entry says mixr $VersionA"
    Assert (Test-Path $startMenuLink) 'the Start menu entry exists'
    Assert ((Get-RunValue 'mixr') -ieq $expectedRun) 'a first install starts with Windows: the Run value is set'
    Assert (@(Get-Apps).Count -eq 0) 'a silent install does not start mixr'
    Assert-QuitEventClear
    # Setup starts the guard at the end. It leaves at once when nothing is parked.
    Wait-Until 30 'the first guard to leave' { @(Get-Guards).Count -eq 0 } | Out-Null
    $runAfterInstall = Get-RunValue 'mixr'

    Step 'Automatic update from A to B'
    $testApp = Join-Path $env:TEMP 'mixr-parked-app\mixr-test-app.exe'
    New-Item -ItemType Directory -Force (Split-Path $testApp) | Out-Null
    Copy-Item (Join-Path $env:windir 'System32\cmd.exe') $testApp
    # One closed app whose file exists: the guard has nothing to put back and stays alive for it.
    $parkedEntry = [ordered]@{
        app = 'mixr-test-app.exe'
        path = $testApp
        quietEndpointId = '{0.0.0.00000000}.{00000000-0000-0000-0000-000000000001}'
        prior = @($null, $null, $null)
    }
    $parkedJson = ConvertTo-Json -InputObject @($parkedEntry) -Compress -Depth 4
    Write-Utf8 $parkedFile $parkedJson
    Start-MixrTray
    $firstApp = @(Get-Apps)[0].ProcessId
    $oldGuards = @(Get-Guards | ForEach-Object { $_.ProcessId })
    Write-Host "mixr A runs as process $firstApp, guards: $($oldGuards -join ', ')"
    $waited = [System.Diagnostics.Stopwatch]::StartNew()
    Wait-Until $UpdateTimeoutSeconds "mixr to update itself to $VersionB" {
        (Get-ExeVersion $appExe) -eq $VersionB -and (@(Get-Apps | Where-Object { $_.ProcessId -ne $firstApp }).Count -ge 1)
    } | Out-Null
    Write-Host "updated after $([int]$waited.Elapsed.TotalSeconds) s"
    Assert ($waited.Elapsed.TotalSeconds -ge 90) 'the update waited for silence first (at least 90 s)'
    Assert ((Get-ExeVersion $appExe) -eq $VersionB) "mixr.exe is version $VersionB"
    Assert (-not (Test-Path (Join-Path $appDir 'next')) -and -not (Test-Path (Join-Path $appDir 'previous'))) 'no half of the swap is left'
    $entry = Get-ItemProperty -LiteralPath $uninstallKey
    Assert ($entry.DisplayVersion -eq $VersionB) "the uninstall entry says $VersionB"
    Assert (@(Get-Apps).Count -eq 1 -and @(Get-Apps)[0].CommandLine -match '--tray') 'mixr runs again, in the tray'
    Assert ((Get-Content $parkedFile -Raw) -match 'mixr-test-app\.exe') 'parked.json survived the update'
    Assert (@($oldGuards | Where-Object { Get-Process -Id $_ -ErrorAction SilentlyContinue }).Count -eq 0) 'the guards of version A are gone'
    Wait-Until 60 'a guard of the new version' {
        @(Get-Guards | Where-Object { $_.ExecutablePath -ieq $appExe -and $oldGuards -notcontains $_.ProcessId }).Count -ge 1
    } | Out-Null
    Write-Host 'ok  a guard of the new version runs'
    Assert ((Get-RunValue 'mixr') -ieq $runAfterInstall) 'the Run value is unchanged by the update'
    Assert-QuitEventClear

    Step 'An update left from an earlier run goes in before mixr starts routing'
    Assert ((Invoke-Setup $SetupA @() 'back-to-a.log') -eq 0) 'setup A puts the older version back'
    $updates = Join-Path $dataDir 'updates'
    if (Test-Path $updates) { Remove-Item $updates -Recurse -Force }
    New-Item -ItemType Directory $updates | Out-Null
    Copy-Item $SetupB (Join-Path $updates "mixr-setup-$VersionB.exe")
    Copy-Item (Join-Path $feedFolder 'update.json') (Join-Path $updates 'ready.json')
    Start-Process -FilePath $appExe -ArgumentList '--tray' | Out-Null
    Wait-Until 60 "version $VersionB right after the start" { (Get-ExeVersion $appExe) -eq $VersionB -and @(Get-Apps).Count -eq 1 } | Out-Null
    Write-Host 'ok  it went in without waiting for silence'

    Step 'A swap that broke off between its two moves is repaired'
    Stop-Mixr
    Start-Sleep -Seconds 2
    Rename-Item $binDir 'previous'
    Assert ((Invoke-Setup $SetupB @('/update=tray') 'broken-swap.log') -eq 0) 'setup B exits with 0'
    Assert ((Get-ExeVersion $appExe) -eq $VersionB) 'mixr.exe is back'
    Assert (-not (Test-Path (Join-Path $appDir 'previous'))) 'the backup is gone'
    Wait-Until 60 'mixr to run' { @(Get-Apps).Count -eq 1 } | Out-Null

    Step 'A setup that does nothing: mixr starts anyway and does not try again'
    Assert ((Invoke-Setup $SetupA @() 'back-to-a-again.log') -eq 0) 'setup A puts the older version back'
    $dud = Join-Path $updates "mixr-setup-$VersionB.exe"
    Copy-Item (Join-Path $env:windir 'System32\where.exe') $dud -Force
    Remove-Item (Join-Path $updates 'tried') -ErrorAction SilentlyContinue
    Write-Utf8 (Join-Path $updates 'ready.json') ('{{"version":"{0}","sha256":"{1}"}}' -f $VersionB, (Get-FileHash -Algorithm SHA256 $dud).Hash.ToLowerInvariant())
    Start-MixrTray
    Assert ((Get-ExeVersion $appExe) -eq $VersionA) 'the installed version still runs'
    Assert ((Get-Content (Join-Path $updates 'tried') -Raw).Trim() -eq $VersionB) 'the try is on record'
    Assert ((Invoke-Setup $SetupB @('/update=tray') 'to-b.log') -eq 0) 'setup B installs over it'
    Wait-Until 60 'mixr B in the tray' { (Get-ExeVersion $appExe) -eq $VersionB -and @(Get-Apps).Count -eq 1 } | Out-Null

    Step 'A Run value removed before an update stays removed'
    Remove-ItemProperty -Path $runKey -Name 'mixr'
    $beforeApp = @(Get-Apps)[0].ProcessId
    Assert ((Invoke-Setup $SetupB @('/update=tray') 'update-without-run.log') -eq 0) 'setup B with /update=tray exits with 0'
    Assert ($null -eq (Get-RunValue 'mixr')) 'the Run value is still removed after the update'
    Wait-Until 60 'mixr to come back after the update' { @(Get-Apps | Where-Object { $_.ProcessId -ne $beforeApp }).Count -ge 1 } | Out-Null
    Assert (@(Get-Apps)[0].CommandLine -match '--tray') 'mixr came back in the tray'
    Assert-QuitEventClear

    Step 'A wizard run follows the Run value'
    Assert ((Invoke-Setup $SetupB @() 'reinstall-without-run.log') -eq 0) 'setup B without /update exits with 0'
    Assert ($null -eq (Get-RunValue 'mixr')) 'a reinstall without a Run value leaves it off'
    Assert (@(Get-Apps).Count -eq 0) 'a silent wizard run stops mixr and does not start it'
    try {
        Start-Process -FilePath $SetupB | Out-Null
        Wait-Until 60 'the wizard window' { Get-WizardWindow } | Out-Null
        Start-Sleep -Seconds 2
        Save-WizardWindow 'wizard-reinstall-1-welcome.png'
        Send-Keys '%n'
        Save-WizardWindow 'wizard-reinstall-2-tasks-unchecked.png'
    }
    catch { Write-Host "::warning::Reinstall screenshots incomplete: $($_.Exception.Message)" }
    finally {
        Get-WizardWindow | Stop-Process -Force -ErrorAction SilentlyContinue
        Start-Sleep -Seconds 3
    }
    Set-ItemProperty -Path $runKey -Name 'mixr' -Value '"C:\elsewhere\mixr.exe" --tray'
    Assert ((Invoke-Setup $SetupB @() 'reinstall-with-run.log') -eq 0) 'setup B exits with 0 again'
    Assert ((Get-RunValue 'mixr') -ieq $expectedRun) 'a reinstall with a Run value writes it for this folder'
    Assert-QuitEventClear

    Step 'mixr quits when it is asked to while its window still loads'
    foreach ($delay in 300, 1000, 2000, 4000) {
        Start-Process -FilePath $appExe | Out-Null
        Wait-Until 30 'mixr to start' { Get-Apps } | Out-Null
        Start-Sleep -Milliseconds $delay
        $quit = New-Object System.Threading.EventWaitHandle $false, 'ManualReset', 'Local\mixr-quit'
        try {
            $quit.Set() | Out-Null
            Wait-Until 20 "mixr to quit $delay ms after it started" { @(Get-MixrProcesses).Count -eq 0 } | Out-Null
        }
        finally { $quit.Reset() | Out-Null; $quit.Dispose() }
        Write-Host "ok  mixr quit when asked $delay ms after it started"
    }

    Step 'Uninstall while the journal still has an entry: it stops and keeps mixr'
    Write-Utf8 $parkedFile $parkedJson
    Start-MixrTray
    $code = Invoke-Uninstall 'uninstall-parked.log'
    Write-Host "uninstaller exit code $code"
    Assert (Test-Path $appExe) 'mixr.exe is still installed'
    Assert (Test-Path $uninstallKey) 'the uninstall entry is still there'
    Wait-Until 30 'mixr and its guard to come back' { @(Get-Apps).Count -eq 1 -and @(Get-Guards).Count -ge 1 } | Out-Null
    Write-Host 'ok  mixr and its guard run again'
    Assert ((Get-Content $parkedFile -Raw) -match 'mixr-test-app\.exe') 'parked.json is kept'
    Assert ($null -ne (Get-RunValue 'mixr')) 'the Run value is kept'
    Assert-QuitEventClear

    Step 'Uninstall with an empty journal: everything goes but config.json'
    Write-Utf8 $parkedFile '[]'
    Write-Utf8 (Join-Path $dataDir 'config.json') '{}'
    foreach ($folder in 'webview', 'updates') {
        New-Item -ItemType Directory -Force (Join-Path $dataDir $folder) | Out-Null
        Set-Content (Join-Path $dataDir "$folder\x.txt") 'x'
    }
    Set-Content (Join-Path $dataDir 'update.log') 'x'
    Set-ItemProperty -Path $runKey -Name 'mixr recovery' -Value ('"' + $appExe + '" --guard')
    Start-MixrTray
    Assert ((Invoke-Uninstall 'uninstall-empty.log') -eq 0) 'the uninstaller exits with 0'
    Assert (-not (Test-Path $appExe)) 'mixr.exe is gone'
    Assert (-not (Test-Path (Join-Path $appDir 'unins000.exe'))) 'the uninstaller is gone'
    Assert (-not (Test-Path $uninstallKey)) 'the uninstall entry is gone'
    Assert (-not (Test-Path $startMenuLink)) 'the Start menu entry is gone'
    Assert ($null -eq (Get-RunValue 'mixr') -and $null -eq (Get-RunValue 'mixr recovery')) 'both Run values are gone'
    Assert (@(Get-MixrProcesses).Count -eq 0) 'no mixr process is left'
    $left = @(Get-ChildItem $dataDir -Force | ForEach-Object { $_.Name })
    Assert ($left.Count -eq 1 -and $left[0] -eq 'config.json') "only config.json is left in the data folder (found: $($left -join ', '))"
    Assert-QuitEventClear

    Write-Host ''
    Write-Host 'installer-test PASSED' -ForegroundColor Green
}
catch {
    Write-Host ''
    Write-Host "installer-test FAILED: $($_.Exception.Message)" -ForegroundColor Red
    Write-Host $_.ScriptStackTrace
    Show-Diagnostics
    $failed = $true
}
finally {
    Stop-Mixr
    if ($feedJob) { Stop-Job $feedJob -ErrorAction SilentlyContinue; Remove-Job $feedJob -Force -ErrorAction SilentlyContinue }
    if ($originalTheme) {
        foreach ($name in 'AppsUseLightTheme', 'SystemUsesLightTheme') {
            if ($null -ne $originalTheme.$name) { Set-ItemProperty -Path $themeKey -Name $name -Value $originalTheme.$name -Type DWord }
        }
    }
}
if ($failed) { exit 1 }
