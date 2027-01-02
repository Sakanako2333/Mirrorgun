[CmdletBinding()]
param(
    [switch]$SyncUpstream,
    [switch]$SkipTests,
    [string]$OutputDir,
    [string]$DeployCliDir,
    [string]$DeployGuiDir
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = Join-Path $repoRoot 'dist\fork-win-x64'
} else {
    $OutputDir = [System.IO.Path]::GetFullPath($OutputDir)
}

function Resolve-DotNet10 {
    $candidates = [System.Collections.Generic.List[string]]::new()
    if (Test-Path -LiteralPath 'C:\Tools\dotnet10\dotnet.exe') {
        $candidates.Add('C:\Tools\dotnet10\dotnet.exe')
    }
    if (-not [string]::IsNullOrWhiteSpace($env:USERPROFILE)) {
        $userDotNet = Join-Path $env:USERPROFILE '.dotnet\dotnet.exe'
        if (Test-Path -LiteralPath $userDotNet) {
            $candidates.Add($userDotNet)
        }
    }
    $pathCmd = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($null -ne $pathCmd -and -not [string]::IsNullOrWhiteSpace($pathCmd.Source)) {
        $candidates.Add($pathCmd.Source)
    }

    $seen = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    foreach ($exe in $candidates) {
        if (-not $seen.Add($exe)) { continue }
        $prevEap = $ErrorActionPreference
        try {
            $ErrorActionPreference = 'Continue'
            $sdks = & $exe --list-sdks 2>$null
            if ($LASTEXITCODE -eq 0 -and $sdks) {
                foreach ($line in $sdks) {
                    if ($line -match '^(\d+)\.') {
                        if ([int]$Matches[1] -ge 10) {
                            return $exe
                        }
                    }
                }
            }
            $ver = (& $exe --version 2>$null | Select-Object -First 1)
            if ($LASTEXITCODE -eq 0 -and $ver -match '^(\d+)\.' -and [int]$Matches[1] -ge 10) {
                return $exe
            }
        } catch {
        } finally {
            $ErrorActionPreference = $prevEap
        }
    }

    throw 'No .NET 10+ SDK found. Checked C:\Tools\dotnet10\dotnet.exe, %USERPROFILE%\.dotnet\dotnet.exe, and PATH.'
}

function Resolve-Python3 {
    $probes = @(
        @{ Exe = 'python';  PrefixArgs = @() },
        @{ Exe = 'py';      PrefixArgs = @('-3') },
        @{ Exe = 'python3'; PrefixArgs = @() }
    )

    foreach ($probe in $probes) {
        $cmd = Get-Command $probe.Exe -ErrorAction SilentlyContinue
        if ($null -eq $cmd) { continue }
        $prevEap = $ErrorActionPreference
        try {
            $ErrorActionPreference = 'Continue'
            $out = & $cmd.Source @($probe.PrefixArgs) -c 'import sys; print(sys.version_info[0])' 2>$null
            if ($LASTEXITCODE -eq 0 -and ($out | Select-Object -First 1) -match '^\s*(\d+)\s*$' -and [int]$Matches[1] -ge 3) {
                return @{ Exe = $cmd.Source; PrefixArgs = $probe.PrefixArgs }
            }
        } catch {
        } finally {
            $ErrorActionPreference = $prevEap
        }
    }

    throw 'Python 3 is required to verify PE CETCompat=false flags (matching tools/publish.sh), but no working Python 3 interpreter was found.'
}

function Invoke-Checked {
    param(
        [Parameter(Mandatory)][string]$FilePath,
        [Parameter(Mandatory)][string[]]$ArgumentList,
        [Parameter(Mandatory)][string]$Description
    )
    Write-Host "==> $Description"
    & $FilePath @ArgumentList
    if ($LASTEXITCODE -ne 0) {
        throw "$Description failed with exit code $LASTEXITCODE."
    }
}

function Assert-NotCetCompat {
    param(
        [Parameter(Mandatory)][hashtable]$Python,
        [Parameter(Mandatory)][string]$ExePath
    )
    $script = @'
import struct, sys
path = sys.argv[1]
with open(path, 'rb') as f:
    d = f.read()
pe = struct.unpack_from('<I', d, 0x3c)[0]
count, size = struct.unpack_from('<H', d, pe + 6)[0], struct.unpack_from('<H', d, pe + 20)[0]
sections = [struct.unpack_from('<IIII', d, pe + 24 + size + 40 * i + 8) for i in range(count)]
at, length = struct.unpack_from('<II', d, pe + 24 + 112 + 6 * 8)
if at and length:
    start = next(raw + at - va for virtual, va, stored, raw in sections if va <= at < va + max(virtual, stored))
    for entry in range(start, start + length, 28):
        kind, _, _, where = struct.unpack_from('<IIII', d, entry + 12)
        if kind == 20 and struct.unpack_from('<I', d, where)[0] & 1:
            sys.exit(f'{path}: marked as CET compatible. It would not start on an unpatched Windows 11.')
print(f'{path}: Not marked as CET compatible.')
'@
    & $Python.Exe @($Python.PrefixArgs) -c $script $ExePath
    if ($LASTEXITCODE -ne 0) {
        throw "CETCompat verification failed for $ExePath."
    }
}

function Write-Sha256 {
    param([Parameter(Mandatory)][string]$FilePath)
    $hash = (Get-FileHash -LiteralPath $FilePath -Algorithm SHA256).Hash.ToLowerInvariant()
    $name = Split-Path -Leaf $FilePath
    $line = "$hash  $name"
    $sidecar = "$FilePath.sha256"
    [System.IO.File]::WriteAllText($sidecar, "$line`n", [System.Text.UTF8Encoding]::new($false))
    Write-Host "SHA-256 ($name): $hash"
    return $hash
}

function Test-SameFullPath {
    param(
        [Parameter(Mandatory)][string]$PathA,
        [Parameter(Mandatory)][string]$PathB
    )
    $normA = [System.IO.Path]::TrimEndingDirectorySeparator([System.IO.Path]::GetFullPath($PathA))
    $normB = [System.IO.Path]::TrimEndingDirectorySeparator([System.IO.Path]::GetFullPath($PathB))
    return [System.StringComparer]::OrdinalIgnoreCase.Equals($normA, $normB)
}

function Copy-FileVerifiedAtomic {
    param(
        [Parameter(Mandatory)][string]$SourcePath,
        [Parameter(Mandatory)][string]$DestinationPath,
        [Parameter(Mandatory)][string]$ExpectedSha256
    )
    $tmpPath = "$DestinationPath.tmp"
    if (Test-Path -LiteralPath $tmpPath) {
        Remove-Item -LiteralPath $tmpPath -Force
    }
    try {
        Copy-Item -LiteralPath $SourcePath -Destination $tmpPath -Force
        $actualSha = (Get-FileHash -LiteralPath $tmpPath -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($actualSha -ne $ExpectedSha256) {
            throw "SHA-256 mismatch for staged file $tmpPath (expected $ExpectedSha256, got $actualSha)."
        }
        Move-Item -LiteralPath $tmpPath -Destination $DestinationPath -Force
    }
    catch {
        if (Test-Path -LiteralPath $tmpPath) {
            Remove-Item -LiteralPath $tmpPath -Force -ErrorAction SilentlyContinue
        }
        throw
    }
}

Push-Location $repoRoot
try {
    $dotnetExe = Resolve-DotNet10
    $dotnetDir = Split-Path -Parent $dotnetExe
    $env:DOTNET_ROOT = $dotnetDir
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:DOTNET_NOLOGO = '1'
    $env:RONMODS_PATIENCE = '3'

    $python = Resolve-Python3

    $propsPath = Join-Path $repoRoot 'Directory.Build.props'
    $version = 'unknown'
    if (Test-Path -LiteralPath $propsPath) {
        $propsContent = Get-Content -LiteralPath $propsPath -Raw
        if ($propsContent -match '<Version>([^<]+)</Version>') {
            $version = $Matches[1].Trim()
        }
    }

    $workBase = if (-not [string]::IsNullOrWhiteSpace($env:RONMODS_BUILD)) {
        Join-Path $env:RONMODS_BUILD 'fork-publish'
    } else {
        Join-Path ([System.IO.Path]::GetTempPath()) 'ronmods-fork-publish'
    }

    Write-Host "Repository : $repoRoot"
    Write-Host "Version    : $version"
    Write-Host "DotNet SDK : $dotnetExe"
    Write-Host "Python 3   : $($python.Exe)"
    Write-Host "WorkBase   : $workBase"
    Write-Host "OutputDir  : $OutputDir"

    if ($SyncUpstream) {
        $dirty = & git status --porcelain
        if ($LASTEXITCODE -ne 0) {
            throw 'Failed to inspect git working tree status.'
        }
        if ($dirty) {
            throw 'Working tree has uncommitted changes. Commit or stash your changes before running -SyncUpstream.'
        }

        $prevEap = $ErrorActionPreference
        try {
            $ErrorActionPreference = 'Continue'
            & git remote get-url upstream *> $null
            $remoteExit = $LASTEXITCODE
        }
        finally {
            $ErrorActionPreference = $prevEap
        }
        if ($remoteExit -ne 0) {
            throw "Git remote 'upstream' is not configured. Add it first with: git remote add upstream <url>"
        }

        Invoke-Checked -FilePath 'git' -ArgumentList @('fetch', 'upstream') -Description 'git fetch upstream'

        Write-Host '==> git rebase upstream/main'
        $prevEap = $ErrorActionPreference
        try {
            $ErrorActionPreference = 'Continue'
            & git rebase upstream/main
            $rebaseExit = $LASTEXITCODE
        }
        finally {
            $ErrorActionPreference = $prevEap
        }
        if ($rebaseExit -ne 0) {
            $gitDir = (& git rev-parse --git-dir).Trim()
            if ((Test-Path -LiteralPath (Join-Path $gitDir 'rebase-merge')) -or (Test-Path -LiteralPath (Join-Path $gitDir 'rebase-apply'))) {
                Write-Warning 'Rebase hit conflicts; aborting rebase cleanly so the working tree stays intact.'
                $prevEap = $ErrorActionPreference
                try {
                    $ErrorActionPreference = 'Continue'
                    & git rebase --abort
                }
                finally {
                    $ErrorActionPreference = $prevEap
                }
            }
            throw 'git rebase upstream/main encountered conflicts and was aborted. Resolve manually with git rebase upstream/main.'
        }
    }

    if (-not $SkipTests) {
        $textsWork = Join-Path $workBase 'texts'
        $testWork = Join-Path $workBase 'tests'

        Invoke-Checked -FilePath $dotnetExe -ArgumentList @('run', '--project', 'tools/texts', '--artifacts-path', $textsWork, '--', 'check') -Description 'Text & translation check (tools/texts -- check)'

        $cliTestProj = Join-Path $repoRoot 'tests\RonMods.Cli.Tests\RonMods.Cli.Tests.csproj'
        if (Test-Path -LiteralPath $cliTestProj) {
            Invoke-Checked -FilePath $dotnetExe -ArgumentList @('build', $cliTestProj, '-c', 'Release', '--artifacts-path', $testWork, '-v', 'q') -Description 'Build CLI & Control tests (tests/RonMods.Cli.Tests)'
            Invoke-Checked -FilePath $dotnetExe -ArgumentList @('run', '--no-build', '-c', 'Release', '--project', $cliTestProj, '--artifacts-path', $testWork) -Description 'Run CLI & Control tests (tests/RonMods.Cli.Tests)'
        } else {
            Write-Host "Note: $cliTestProj not found; skipping CLI test project."
        }

        $appTestProj = Join-Path $repoRoot 'tests\RonMods.App.Tests\RonMods.App.Tests.csproj'
        if (Test-Path -LiteralPath $appTestProj) {
            Invoke-Checked -FilePath $dotnetExe -ArgumentList @('build', $appTestProj, '-c', 'Release', '--artifacts-path', $testWork, '-v', 'q') -Description 'Build App tests (tests/RonMods.App.Tests)'
            Invoke-Checked -FilePath $dotnetExe -ArgumentList @('run', '--no-build', '-c', 'Release', '--project', $appTestProj, '--artifacts-path', $testWork, '--', '-class', 'RonMods.App.Tests.MainWindowTests') -Description 'Run MainWindowTests (tests/RonMods.App.Tests)'
        } else {
            Write-Host "Note: $appTestProj not found; skipping App test project."
        }
    }

    $appWork = Join-Path $workBase 'app'
    $cliWork = Join-Path $workBase 'cli'
    $appOut = Join-Path $appWork 'out'
    $cliOut = Join-Path $cliWork 'out'

    if (Test-Path -LiteralPath $appOut) { Remove-Item -LiteralPath $appOut -Recurse -Force }
    if (Test-Path -LiteralPath $cliOut) { Remove-Item -LiteralPath $cliOut -Recurse -Force }

    $commonPublishFlags = @(
        '-c', 'Release',
        '-r', 'win-x64',
        '--self-contained',
        '-v', 'q',
        '-p:PublishSingleFile=true',
        '-p:IncludeNativeLibrariesForSelfExtract=true',
        '-p:EnableCompressionInSingleFile=true',
        '-p:DebugType=none',
        '-p:DebugSymbols=false',
        '-p:SatelliteResourceLanguages=zh-Hans'
    )

    $appPublishArgs = @('publish', 'src/RonMods.App') + $commonPublishFlags + @(
        '--artifacts-path', $appWork,
        '-p:NexusTesting=false',
        '-o', $appOut
    )
    Invoke-Checked -FilePath $dotnetExe -ArgumentList $appPublishArgs -Description 'Publish Mirrorgun.exe (win-x64 single-file)'

    $cliPublishArgs = @('publish', 'src/RonMods.Cli') + $commonPublishFlags + @(
        '--artifacts-path', $cliWork,
        '-o', $cliOut
    )
    Invoke-Checked -FilePath $dotnetExe -ArgumentList $cliPublishArgs -Description 'Publish mirrorgun-cli.exe (win-x64 single-file)'

    New-Item -ItemType Directory -Path $OutputDir -Force | Out-Null

    $builtGui = Join-Path $appOut 'Mirrorgun.exe'
    $builtCli = Join-Path $cliOut 'mirrorgun-cli.exe'
    if (-not (Test-Path -LiteralPath $builtGui)) { throw "Published GUI binary not found: $builtGui" }
    if (-not (Test-Path -LiteralPath $builtCli)) { throw "Published CLI binary not found: $builtCli" }

    $finalGui = Join-Path $OutputDir 'Mirrorgun.exe'
    $finalCli = Join-Path $OutputDir 'mirrorgun-cli.exe'
    Copy-Item -LiteralPath $builtGui -Destination $finalGui -Force
    Copy-Item -LiteralPath $builtCli -Destination $finalCli -Force

    Write-Host '==> Verify PE CETCompat=false flags'
    Assert-NotCetCompat -Python $python -ExePath $finalGui
    Assert-NotCetCompat -Python $python -ExePath $finalCli

    Write-Host '==> Compute SHA-256 digests'
    $guiSha = Write-Sha256 -FilePath $finalGui
    $cliSha = Write-Sha256 -FilePath $finalCli

    if (-not [string]::IsNullOrWhiteSpace($DeployCliDir)) {
        $cliDestDir = [System.IO.Path]::GetFullPath($DeployCliDir)
        New-Item -ItemType Directory -Path $cliDestDir -Force | Out-Null
        $cliDest = Join-Path $cliDestDir 'mirrorgun-cli.exe'
        if (Test-SameFullPath -PathA $finalCli -PathB $cliDest) {
            Write-Host "Skipped CLI deploy (source and destination are identical): $cliDest"
        } else {
            Copy-FileVerifiedAtomic -SourcePath $finalCli -DestinationPath $cliDest -ExpectedSha256 $cliSha
            Write-Host "Deployed CLI -> $cliDest"
        }
    }

    if (-not [string]::IsNullOrWhiteSpace($DeployGuiDir)) {
        $guiDestDir = [System.IO.Path]::GetFullPath($DeployGuiDir)
        $guiDest = Join-Path $guiDestDir 'Mirrorgun.exe'
        if (Test-SameFullPath -PathA $finalGui -PathB $guiDest) {
            Write-Host "Skipped GUI deploy (source and destination are identical): $guiDest"
        } else {
            $running = @(Get-Process -Name 'Mirrorgun' -ErrorAction SilentlyContinue)
            if ($running.Count -gt 0) {
                $pids = ($running | ForEach-Object { $_.Id }) -join ', '
                throw "Cannot deploy Mirrorgun.exe while Mirrorgun is running (PID: $pids). Close Mirrorgun and re-run."
            }

            New-Item -ItemType Directory -Path $guiDestDir -Force | Out-Null
            $guiBackup = Join-Path $guiDestDir 'Mirrorgun.official.bak.exe'

            if ((Test-Path -LiteralPath $guiDest) -and -not (Test-Path -LiteralPath $guiBackup)) {
                Copy-Item -LiteralPath $guiDest -Destination $guiBackup
                Write-Host "Backed up original GUI -> $guiBackup"
            }

            Copy-FileVerifiedAtomic -SourcePath $finalGui -DestinationPath $guiDest -ExpectedSha256 $guiSha
            Write-Host "Deployed GUI -> $guiDest"
        }
    }

    Write-Host 'Done.'
}
finally {
    Pop-Location
}
