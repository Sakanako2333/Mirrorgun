# Starts the published program on Windows, with a made-up game folder, and looks whether the window opens, stays, answers and
# closes, and whether starting it changed the game. Usage: smoke.ps1 -Program <Mirrorgun.exe> -Settings <output of "--sandbox">
param([Parameter(Mandatory)][string]$Program, [Parameter(Mandatory)][string]$Settings)
$ErrorActionPreference = 'Stop'
foreach ($line in Get-Content $Settings -Encoding UTF8) {
    if ($line -match "^\`$env:(RONMODS_\w+) = '(.*)'$") { Set-Item "env:$($Matches[1])" $Matches[2].Replace("''", "'") }
}
if (-not $env:RONMODS_DATA -or -not $env:RONMODS_GAME) { throw 'The settings of the sandbox could not be read.' }

function Snapshot { Get-ChildItem $env:RONMODS_GAME -Recurse -File | ForEach-Object { "$($_.FullName) $((Get-FileHash $_.FullName).Hash)" } | Sort-Object }

# -Asks: there are changes that are not applied, so the program asks before it closes. That it is still there is what is expected then.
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
        [void]$process.CloseMainWindow()
        if ($Asks) {
            if ($process.WaitForExit(5000)) { throw "$what closed without asking about the changes that are not applied." }
            $process.Refresh()
            if (-not $process.Responding) { throw "The question of $what before it closes does not answer." }
            return '{0}: window "{1}" after {2:n1} s, asked before closing' -f $what, $title, $opened
        }
        if (-not $process.WaitForExit(20000)) { throw "$what did not close." }
        if ($process.ExitCode -ne 0) { throw "$what closed with $($process.ExitCode)." }
        '{0}: window "{1}" after {2:n1} s, closed properly' -f $what, $title, $opened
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
