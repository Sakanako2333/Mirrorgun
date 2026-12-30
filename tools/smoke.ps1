# Starts the published program on Windows, with a made-up game folder, and looks whether the window opens, stays, answers and
# closes, and whether starting it changed the game. Usage: smoke.ps1 -Program <Mirrorgun.exe> -Settings <output of "--sandbox">
param([Parameter(Mandatory)][string]$Program, [Parameter(Mandatory)][string]$Settings)
$ErrorActionPreference = 'Stop'
foreach ($line in Get-Content $Settings -Encoding UTF8) {
    if ($line -match "^\`$env:(RONMODS_\w+) = '(.*)'$") { Set-Item "env:$($Matches[1])" $Matches[2].Replace("''", "'") }
}
# The question before closing is found by its title.
$env:RONMODS_LANG = 'en'
if (-not $env:RONMODS_DATA -or -not $env:RONMODS_GAME) { throw 'The settings of the sandbox could not be read.' }

function Snapshot { Get-ChildItem $env:RONMODS_GAME -Recurse -File | ForEach-Object { "$($_.FullName) $((Get-FileHash $_.FullName).Hash)" } | Sort-Object }

Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
public static class Win {
    delegate bool Each(IntPtr window, IntPtr unused);
    [DllImport("user32.dll")] static extern bool EnumWindows(Each each, IntPtr unused);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr window, uint which);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr window, StringBuilder text, int size);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr window, uint message, IntPtr a, IntPtr b);
    [DllImport("user32.dll")] public static extern bool IsWindowEnabled(IntPtr window);
    /// The visible windows that belong to this one, which is what dialogs are, with their titles.
    public static Dictionary<IntPtr, string> Dialogs(IntPtr owner) {
        var found = new Dictionary<IntPtr, string>();
        EnumWindows((w, _) => {
            if (GetWindow(w, 4) == owner && IsWindowVisible(w)) { var text = new StringBuilder(256); GetWindowText(w, text, 256); found[w] = text.ToString(); }
            return true;
        }, IntPtr.Zero);
        return found;
    }
    public static bool Close(IntPtr window) { return PostMessage(window, 0x10, IntPtr.Zero, IntPtr.Zero); }
}
'@

# Asks the program to close, and gives the window with the question about the changes that are not applied.
function Get-Question($Process, [string]$What) {
    $main = $Process.MainWindowHandle
    if (-not $Process.CloseMainWindow()) { throw "$What could not be asked to close: $([string]::Join(', ', [Win]::Dialogs($main).Values))" }
    $watch = [Diagnostics.Stopwatch]::StartNew()
    while ($watch.Elapsed.TotalSeconds -lt 15) {
        if ($Process.HasExited) { throw "$What closed without asking about the changes that are not applied." }
        $dialogs = [Win]::Dialogs($main)
        foreach ($window in $dialogs.Keys) { if ($dialogs[$window] -eq 'Close the program') { return $window } }
        Start-Sleep -Milliseconds 200
    }
    throw "$What did not ask before closing. Its other windows: $([string]::Join(', ', $dialogs.Values))"
}

# -Asks: there are changes that are not applied, so the program asks before it closes. Cancelled, it stays; answered, it closes.
function Try-Program([string[]]$Arguments, [switch]$Asks) {
    $what = "Mirrorgun $Arguments"
    $start = @{ FilePath = $Program; PassThru = $true }
    if ($Arguments) { $start.ArgumentList = $Arguments }
    $process = Start-Process @start
    try {
        $watch = [Diagnostics.Stopwatch]::StartNew()
        # The first start unpacks the program, which takes a while on a slow computer.
        while ($process.MainWindowHandle -eq 0) {
            if ($process.HasExited) { throw "$what ended with $($process.ExitCode) before its window opened." }
            if ($watch.Elapsed.TotalSeconds -gt 90) { throw "$what has no window after 90 seconds." }
            Start-Sleep -Milliseconds 300
            $process.Refresh()
        }
        $opened = $watch.Elapsed.TotalSeconds
        Start-Sleep -Seconds 8
        $process.Refresh()
        if ($process.HasExited) { throw "$what ended with $($process.ExitCode) soon after its window opened." }
        if (-not $process.Responding) { throw "The window of $what does not answer." }
        $title = $process.MainWindowTitle
        if ($Asks) {
            $question = Get-Question $process $what
            [void][Win]::Close($question)
            $watch.Restart()
            while ([Win]::Dialogs($process.MainWindowHandle).Count -gt 0 -or -not [Win]::IsWindowEnabled($process.MainWindowHandle)) {
                if ($process.HasExited) { throw "$what closed although the question was cancelled." }
                if ($watch.Elapsed.TotalSeconds -gt 15) { throw "$what cannot be used after the question was cancelled." }
                Start-Sleep -Milliseconds 200
            }
            Start-Sleep -Seconds 2
            $process.Refresh()
            if ($process.HasExited) { throw "$what closed although the question was cancelled." }
            if (-not $process.Responding) { throw "$what does not answer after the question was cancelled." }
            $question = Get-Question $process $what
            $name = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, 'Close without applying')
            $kind = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Button)
            $button = [System.Windows.Automation.AutomationElement]::FromHandle($question).FindFirst('Descendants', (New-Object System.Windows.Automation.AndCondition($name, $kind)))
            if (-not $button) { throw "The question of $what has no button to close without applying." }
            $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        }
        elseif (-not $process.CloseMainWindow()) { throw "$what could not be asked to close." }
        if (-not $process.WaitForExit(20000)) { throw "$what did not close." }
        if ($process.ExitCode -ne 0) { throw "$what closed with $($process.ExitCode)." }
        '{0}: window "{1}" after {2:n1} s, {3}closed properly' -f $what, $title, $opened, $(if ($Asks) { 'asked, stayed when cancelled, asked again, ' })
    }
    finally { if (-not $process.HasExited) { $process.Kill() } }
}

$before = Snapshot
Try-Program @()
Try-Program @('--demo') -Asks
$crash = Get-ChildItem $env:RONMODS_DATA -Recurse -Filter crash.txt -ErrorAction SilentlyContinue
if ($crash) { Get-Content $crash[0].FullName -Encoding UTF8; throw 'The program wrote a crash report.' }
$log = Get-ChildItem (Join-Path $env:RONMODS_DATA 'logs') -Filter *.txt -ErrorAction SilentlyContinue | Select-Object -First 1
if (-not $log) { throw 'The program wrote no log.' }
$errors = Select-String -Path $log.FullName -Pattern '意外退出|后台错误' -Encoding UTF8
if ($errors) { $errors; throw 'The log has errors.' }
if (Compare-Object $before (Snapshot)) { throw 'Starting the program changed the game folder.' }
'The game folder is as it was.'
