# 沙箱菜单。只动这个文件夹里的东西：旁边的 sandbox 是模拟的游戏、存档和 Mod 库，随时可以重来。
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$box = Join-Path $root 'sandbox'
$scenes = Join-Path $root 'scenes'
$program = Join-Path $root 'Mirrorgun-sandbox.exe'
$note = Join-Path $box 'scene.txt'

function Get-GameRoot { Join-Path $box 'SteamLibrary\steamapps\common\Ready Or Not' }
function Test-Running { [bool](Get-Process -Name 'Mirrorgun-sandbox' -ErrorAction SilentlyContinue) }
function Test-Box { (Test-Path -LiteralPath (Join-Path $box '.ronmods-sandbox')) -and (Test-Path -LiteralPath $note) }

function Reset-Box([string]$Scene) {
    if (Test-Running) { Write-Host '请先关掉 Mirrorgun-sandbox，再重来。' -ForegroundColor Yellow; return }
    if (Test-Path -LiteralPath $box) {
        # 只删自己建的，而且里面没有指向别处的链接。
        if (-not (Test-Path -LiteralPath (Join-Path $box '.ronmods-sandbox'))) { Write-Host "$box 不是沙箱建的文件夹，没有动它。" -ForegroundColor Red; return }
        $links = @(Get-Item -LiteralPath $box -Force) + @(Get-ChildItem -LiteralPath $box -Recurse -Force) | Where-Object { $_.Attributes -band [IO.FileAttributes]::ReparsePoint }
        if ($links) { Write-Host "里面有链接，没有删除：$($links[0].FullName)" -ForegroundColor Red; return }
        Remove-Item -LiteralPath $box -Recurse -Force
    }
    & robocopy.exe (Join-Path $scenes $Scene) $box /E /COPY:DAT /DCOPY:T /NFL /NDL /NJH /NJS /NP | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "复制场景时出错（robocopy $LASTEXITCODE）。" }
    $global:LASTEXITCODE = 0
    Set-Content -LiteralPath $note -Value $Scene -Encoding UTF8
    Write-Host "已准备好：$Scene" -ForegroundColor Green
}

# 每个文件原来的样子记在 scenes\<场景>.txt。看它们现在在哪里、有没有变。
function Test-Files {
    if (-not (Test-Box)) { Write-Host '还没有选场景。' -ForegroundColor Yellow; return 1 }
    $scene = (Get-Content -LiteralPath $note -Encoding UTF8 | Select-Object -First 1).Trim()
    $rows = Get-Content -LiteralPath (Join-Path $scenes "$scene.txt") -Encoding UTF8 | Where-Object { $_ } | ForEach-Object { $p = $_ -split "`t"; [pscustomobject]@{ Kind = $p[0]; Hash = $p[1]; Path = $p[2] } }
    Write-Host "场景：$scene。正在核对 $($rows.Count) 个文件…"
    # 移到一边的、存进库的、当作原文件备份的，都在库里。
    $kept = @{}
    $library = Join-Path $box 'ModLibrary'
    if (Test-Path -LiteralPath $library) { Get-ChildItem -LiteralPath $library -Recurse -File -Force | ForEach-Object { $kept[(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash] = $_.FullName } }
    $same = 0; $moved = @(); $backed = @(); $lost = @(); $touched = @()
    foreach ($row in $rows) {
        $file = Join-Path $box $row.Path
        $now = if (Test-Path -LiteralPath $file) { (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash } else { $null }
        if ($now -eq $row.Hash) { $same++; continue }
        $known = $kept.ContainsKey($row.Hash)
        # 空文件没有内容可丢。
        $empty = $row.Hash -eq 'E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855'
        switch ($row.Kind) {
            'mod' { if ($known -or $empty) { $moved += $row.Path } else { $lost += $row.Path } }
            'vortex' { $moved += $row.Path }
            'game' { if ($known) { $backed += $row.Path } else { $lost += $row.Path } }
            default { if ($known) { $touched += $row.Path } else { $lost += $row.Path } }
        }
    }
    Write-Host "  原样在原处：$same 个" -ForegroundColor Green
    if ($moved) { Write-Host "  已离开游戏的 Mod 文件：$($moved.Count) 个（内容都在 Mod 库里，或者是 Vortex 的）" }
    if ($backed) { Write-Host "  被 Mod 替换、有备份的游戏原文件：$($backed.Count) 个"; $backed | ForEach-Object { Write-Host "    $_" } }
    if ($touched) { Write-Host "  不该动却被移走的（存档、工具、语音、mod.io）：$($touched.Count) 个" -ForegroundColor Red; $touched | ForEach-Object { Write-Host "    $_" -ForegroundColor Red } }
    if ($lost) { Write-Host "  找不到原来内容的：$($lost.Count) 个" -ForegroundColor Red; $lost | ForEach-Object { Write-Host "    $_" -ForegroundColor Red } }
    if ($touched -or $lost) { Write-Host '有问题。请把上面的内容发给 Claude，先不要重来。' -ForegroundColor Red; return 2 }
    Write-Host '没有丢失，也没有动到不该动的。' -ForegroundColor Green
    return 0
}

function Get-HandPaks { @(Get-ChildItem -LiteralPath (Join-Path (Get-GameRoot) 'ReadyOrNot\Content\Paks') -File -Filter '*.pak' | Where-Object { $_.Name -notmatch '^pakchunk\d+-Windows\.pak$' }) }

function Lock-Pak([switch]$CanBeRead) {
    if (-not (Test-Box)) { Write-Host '还没有选场景。' -ForegroundColor Yellow; return }
    $pak = Get-HandPaks | Select-Object -First 1
    if (-not $pak) { Write-Host '游戏里现在没有手动放的 pak。' -ForegroundColor Yellow; return }
    $share = if ($CanBeRead) { [IO.FileShare]::Read } else { [IO.FileShare]::None }
    $stream = New-Object IO.FileStream($pak.FullName, [IO.FileMode]::Open, [IO.FileAccess]::Read, $share)
    try {
        Write-Host "正在占用：$($pak.Name)"
        Write-Host $(if ($CanBeRead) { '现在去接管：它能存进库，但移不走，应该单独说明，其他的照常移走。' } else { '现在去接管：它读不了，应该留在原处并说明，其他的照常接管。' })
        Read-Host '试完按回车松开' | Out-Null
    } finally { $stream.Dispose() }
}

# 和 Vortex 的 Purge 一样：删掉记录里写着的文件，再删记录。
function Clear-Vortex {
    if (-not (Test-Box)) { Write-Host '还没有选场景。' -ForegroundColor Yellow; return }
    $records = @(Get-ChildItem -LiteralPath (Get-GameRoot) -Recurse -File -Filter 'vortex.deployment*.json')
    if (-not $records) { Write-Host '这个场景里没有 Vortex 的部署记录。' -ForegroundColor Yellow; return }
    foreach ($record in $records) {
        $folder = [IO.Path]::GetFullPath($record.DirectoryName)
        foreach ($file in (Get-Content -LiteralPath $record.FullName -Raw -Encoding UTF8 | ConvertFrom-Json).files) {
            $path = [IO.Path]::GetFullPath((Join-Path $folder (Join-Path $file.target $file.relPath)))
            if (-not $path.StartsWith($folder + '\')) { throw "记录指向了别处：$path" }
            if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Force }
        }
        Remove-Item -LiteralPath $record.FullName -Force
    }
    Write-Host '已清除，回到 Mirrorgun 窗口应该会自动解锁。' -ForegroundColor Green
}

function Add-Big([int]$Gigabytes) {
    if (-not (Test-Box)) { Write-Host '还没有选场景。' -ForegroundColor Yellow; return }
    $free = (New-Object IO.DriveInfo([IO.Path]::GetPathRoot($box))).AvailableFreeSpace
    # 游戏里、库里各一份，启用后再一份。
    if ($free -lt 3.2GB * $Gigabytes) { Write-Host "空间不够：需要大约 $([math]::Ceiling(3.2 * $Gigabytes)) GB，只剩 $([math]::Floor($free / 1GB)) GB。" -ForegroundColor Yellow; return }
    $block = New-Object byte[] (16MB)
    (New-Object Random 12).NextBytes($block)
    foreach ($n in 1..$Gigabytes) {
        $stream = [IO.File]::Create((Join-Path (Get-GameRoot) ('ReadyOrNot\Content\Paks\pakchunk99-Mods_Big{0:00}_P.pak' -f $n)))
        try { foreach ($i in 1..64) { [BitConverter]::GetBytes([int]($n * 1000 + $i)).CopyTo($block, 0); $stream.Write($block, 0, $block.Length) } } finally { $stream.Dispose() }
        Write-Host "  已放入第 $n 个，1 GB"
    }
    Write-Host '好了。接管时看一下要多久。它们不在核对的清单里。' -ForegroundColor Green
}

function Select-Scene {
    $all = @(Get-ChildItem -LiteralPath $scenes -Directory | Sort-Object Name)
    foreach ($i in 0..($all.Count - 1)) { Write-Host "  $($i + 1). $($all[$i].Name.Substring(2))" }
    $pick = Read-Host '选哪个场景'
    if ($pick -match '^\d+$' -and [int]$pick -ge 1 -and [int]$pick -le $all.Count) { Reset-Box $all[[int]$pick - 1].Name }
}

# 给自动检查用：menu.ps1 reset <场景> | check | purge
if ($args.Count -gt 0) {
    switch ($args[0]) {
        'reset' { Reset-Box $args[1]; exit 0 }
        'check' { exit (Test-Files) }
        'purge' { Clear-Vortex; exit 0 }
        default { throw "不认识 $($args[0])" }
    }
}

while ($true) {
    Write-Host ''
    Write-Host "Mirrorgun 沙箱    现在的场景：$(if (Test-Box) { (Get-Content -LiteralPath $note -Encoding UTF8 | Select-Object -First 1).Trim().Substring(2) } else { '还没有选' })" -ForegroundColor Cyan
    Write-Host '  1  选场景（也用来重来，之前试的全部清掉）'
    Write-Host '  2  打开 Mirrorgun'
    Write-Host '  3  检查有没有丢文件、动错文件'
    Write-Host '  4  占用一个 pak，让它读不了'
    Write-Host '  5  占用一个 pak，让它移不走'
    Write-Host '  6  模拟在 Vortex 里清除部署'
    Write-Host '  7  放几个大 pak，看速度'
    Write-Host '  8  打开模拟的游戏文件夹'
    Write-Host '  0  退出'
    try {
        switch (Read-Host '选') {
            '1' { Select-Scene }
            '2' { if (Test-Box) { Start-Process -FilePath $program -WorkingDirectory $root } else { Write-Host '请先选场景。' -ForegroundColor Yellow } }
            '3' { Test-Files | Out-Null }
            '4' { Lock-Pak }
            '5' { Lock-Pak -CanBeRead }
            '6' { Clear-Vortex }
            '7' { $n = Read-Host '放几个（每个 1 GB，1 到 20）'; if ($n -match '^\d+$' -and [int]$n -ge 1 -and [int]$n -le 20) { Add-Big ([int]$n) } }
            '8' { if (Test-Box) { Start-Process explorer.exe (Get-GameRoot) } }
            '0' { exit 0 }
        }
    } catch { Write-Host $_.Exception.Message -ForegroundColor Red }
}
