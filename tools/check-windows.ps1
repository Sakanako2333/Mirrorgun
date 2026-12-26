# Mirrorgun: 只读检查脚本
# 只读取信息并显示出来，不修改、不删除、不上传任何文件。用户名会显示为 %USERPROFILE%。
# 运行: powershell -NoProfile -ExecutionPolicy Bypass -File check-windows.ps1 [-GameRoot "D:\SteamLibrary\steamapps\common\Ready Or Not"]
param([string]$GameRoot)
$ErrorActionPreference = 'SilentlyContinue'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

function Hide([string]$t) { if ($t) { $t.Replace('/', '\') -replace [regex]::Escape($env:USERPROFILE), '%USERPROFILE%' } }
function Title([string]$t) { ''; "== $t ==" }
function Size([long]$n) { if ($n -ge 1GB) { '{0:N2} GB' -f ($n / 1GB) } elseif ($n -ge 1MB) { '{0:N1} MB' -f ($n / 1MB) } else { '{0:N0} KB' -f ($n / 1KB) } }
function List([string]$dir, [string]$filter = '*', [switch]$Recurse, [int]$Max = 200) {
    if (-not (Test-Path -LiteralPath $dir)) { "  (不存在) $(Hide $dir)"; return }
    $items = @(Get-ChildItem -LiteralPath $dir -Filter $filter -File -Recurse:$Recurse)
    "  $(Hide $dir)  共 $($items.Count) 个"
    $items | Sort-Object FullName | Select-Object -First $Max | ForEach-Object {
        $links = ''
        if ($_.LinkType) { $links = "  [$($_.LinkType)]" }
        '    {0}  {1}  {2:yyyy-MM-dd}{3}' -f $_.FullName.Substring($dir.Length).TrimStart('\'), (Size $_.Length), $_.LastWriteTime, $links
    }
}

Title '系统'
"  $((Get-CimInstance Win32_OperatingSystem).Caption)  $([Environment]::OSVersion.Version)"
"  长路径支持: $((Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\FileSystem').LongPathsEnabled)"

Title 'Steam'
$steam = (Get-ItemProperty 'HKCU:\Software\Valve\Steam').SteamPath
if (-not $steam) { $steam = (Get-ItemProperty 'HKLM:\SOFTWARE\WOW6432Node\Valve\Steam').InstallPath }
"  Steam: $(Hide $steam)"
$libs = @()
if ($steam) {
    $steam = $steam.Replace('/', '\')
    $libs += $steam
    $vdf = Get-Content -LiteralPath "$steam\steamapps\libraryfolders.vdf" -Raw -Encoding UTF8
    $libs += [regex]::Matches($vdf, '"path"\s+"([^"]+)"') | ForEach-Object { $_.Groups[1].Value.Replace('\\', '\') }
    $libs = $libs | Select-Object -Unique
    $libs | ForEach-Object { "  库: $(Hide $_)" }
}
foreach ($lib in $libs) {
    $acf = "$lib\steamapps\appmanifest_1144200.acf"
    if (Test-Path -LiteralPath $acf) {
        $text = Get-Content -LiteralPath $acf -Raw -Encoding UTF8
        # 引号嵌套写在字符串里时 Windows PowerShell 5.1 会解析失败，所以先取值再拼接。
        foreach ($k in 'installdir', 'buildid', 'LastUpdated', 'StateFlags') {
            $value = [regex]::Match($text, '"' + $k + '"\s+"([^"]*)"').Groups[1].Value
            '  ' + $k + ': ' + $value
            if ($k -eq 'installdir' -and -not $GameRoot) { $GameRoot = $lib + '\steamapps\common\' + $value }
        }
    }
}
if (-not $GameRoot -or -not (Test-Path -LiteralPath $GameRoot)) { '  没有找到游戏。请用 -GameRoot 指定 "Ready Or Not" 文件夹后重试。'; return }

Title '游戏文件夹'
"  $(Hide $GameRoot)"
$drive = Get-Volume -DriveLetter $GameRoot.Substring(0, 1)
"  磁盘 $($drive.DriveLetter): $($drive.FileSystem)  剩余 $(Size $drive.SizeRemaining)"
$content = "$GameRoot\ReadyOrNot\Content"
$acl = Get-Acl -LiteralPath "$content\Paks"
'  Paks 权限:'
$acl.Access | ForEach-Object { "    $($_.IdentityReference.Value -replace [regex]::Escape($env:USERNAME), '<当前用户>'): $($_.FileSystemRights)" }

Title 'exe'
List $GameRoot '*.exe'
List "$GameRoot\ReadyOrNot\Binaries\Win64" '*' -Max 60

Title 'Paks（含子文件夹）'
List "$content\Paks" '*' -Recurse

Title 'FMOD'
List "$content\FMOD\Desktop" '*' -Recurse

Title 'Movies'
List "$content\Movies" '*' -Recurse

Title '语音文件夹'
foreach ($d in 'VO', 'VO_MOD') {
    $p = "$content\$d"
    if (Test-Path -LiteralPath $p) {
        "  $d 存在"
        Get-ChildItem -LiteralPath $p -Directory | ForEach-Object { "    $($_.Name)  $(@(Get-ChildItem -LiteralPath $_.FullName -File -Recurse).Count) 个文件" }
    } else { "  $d 不存在" }
}

Title 'UE4SS / Vortex / mod.io'
foreach ($p in "$GameRoot\ReadyOrNot\Binaries\Win64\dwmapi.dll", "$GameRoot\ReadyOrNot\Binaries\Win64\ue4ss", "$GameRoot\ReadyOrNot\Binaries\Win64\Mods",
    "$content\Paks\mod.io", "$content\Paks\Modio", "$content\Paks\mods", "$content\Paks\~mods", "$env:PUBLIC\mod.io\3791", "$env:LOCALAPPDATA\ReadyOrNot\Saved\Paks", "$env:LOCALAPPDATA\mod.io") {
    '  {0}  {1}' -f $(if (Test-Path -LiteralPath $p) { '有' } else { '无' }), (Hide $p)
}
Get-ChildItem -LiteralPath $GameRoot -Filter 'vortex.deployment*.json' -Recurse -Depth 5 | ForEach-Object { "  Vortex: $(Hide $_.FullName)" }

Title '存档和配置（只列文件名）'
List "$env:LOCALAPPDATA\ReadyOrNot\Saved\SaveGames" '*' -Recurse -Max 80
List "$env:LOCALAPPDATA\ReadyOrNot\Saved\Config\Windows" '*.ini'
''
'检查完成，没有修改任何文件。'
