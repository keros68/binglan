#requires -Version 5.1
<#
文件收纳盒「被压住自动隐藏」守护脚本（外部工具）

用途：当某个文件收纳盒展开后压住了别的收纳盒，把被压住的盒子整窗挪到屏幕外（视觉上彻底消失），
      等它不再被覆盖时再按原坐标挪回，不需要用户手动干预。

为什么放在外部脚本里：
  收纳盒窗口由主程序持续维持可见性与布局（SW_HIDE 会被立刻恢复，改透明度/最小化均无效），
  而把窗口整窗移到屏幕外不会被主程序纠正，因此外部脚本可以在不改动主程序的前提下补上这个交互。

用法：
  powershell -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File .\FileBox-OverlapGuard.ps1
参数：
  -WindowTitle  收纳盒窗口标题，默认「文件收纳盒」
  -PollMs       轮询间隔，默认 350 毫秒
  -OverlapX     横向重叠阈值（像素），默认 40，低于此值不算遮挡
  -OverlapY     纵向重叠阈值（像素），默认 20
  -ExpandedMin  高度大于此值即视为“已展开”，默认 150（折叠后的标题条约 108
  -ParkX/-ParkY 移出屏幕时的目标坐标，默认 -20000
  -LogPath      日志路径，默认 %TEMP%\filebox-overlap-guard.log

说明：
  1) 本脚本只枚举主程序进程下标题匹配的顶层窗口，读取其矩形，不读取主程序配置；
     因此收纳盒换位置、改变宽度或换显示器都不影响判定。
  2) 必须让本进程 DPI 感知，否则 Windows 会把坐标按显示缩放虚拟化，移出屏幕会变成移到 (0,0)。
  3) 同一时刻只允许一个实例（本地 Mutex）。
#>

param(
    [string]$WindowTitle = '文件收纳盒',
    [int]$PollMs = 350,
    [int]$OverlapX = 40,
    [int]$OverlapY = 20,
    [int]$ExpandedMin = 150,
    [int]$ParkX = -20000,
    [int]$ParkY = -20000,
    [string]$LogPath = (Join-Path $env:TEMP 'filebox-overlap-guard.log')
)

Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
using System.Text;
public class FileBoxGuardApi {
    public struct Rect { public int Left; public int Top; public int Right; public int Bottom; }
    public delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc p, IntPtr l);
    [DllImport("user32.dll")] public static extern int GetWindowThreadProcessId(IntPtr h, out int pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll", EntryPoint = "GetWindowRect")] public static extern bool GetWindowRect(IntPtr h, out Rect r);
    [DllImport("user32.dll", EntryPoint = "SetWindowPos")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
}
"@

[void][FileBoxGuardApi]::SetProcessDPIAware()

$mutex = New-Object System.Threading.Mutex($false, 'Local\FileBoxOverlapGuard')
if (-not $mutex.WaitOne(0)) { exit }

$GrowMinPx = 25

function Write-Log($message) {
    $line = (Get-Date -Format 'HH:mm:ss') + '  ' + $message + "`r`n"
    try {
        [System.IO.File]::AppendAllText($LogPath, $line, (New-Object System.Text.UTF8Encoding($false)))
    } catch { }
}

function Get-Boxes {
    $pids = @((Get-Process -Name 'BingLan' -ErrorAction SilentlyContinue).Id)
    if ($pids.Count -eq 0) { return @() }
    $script:boxes = New-Object System.Collections.ArrayList
    $callback = [FileBoxGuardApi+EnumProc]{
        param($hwnd, $lparam)
        $wpid = 0
        [void][FileBoxGuardApi]::GetWindowThreadProcessId($hwnd, [ref]$wpid)
        if ($pids -contains $wpid -and [FileBoxGuardApi]::IsWindowVisible($hwnd)) {
            $title = New-Object System.Text.StringBuilder 256
            [void][FileBoxGuardApi]::GetWindowText($hwnd, $title, 256)
            if ($title.ToString() -eq $WindowTitle) {
                $r = New-Object FileBoxGuardApi+Rect
                [void][FileBoxGuardApi]::GetWindowRect($hwnd, [ref]$r)
                [void]$script:boxes.Add([pscustomobject]@{
                    Hwnd = $hwnd
                    L = $r.Left; T = $r.Top
                    R = $r.Right; B = $r.Bottom
                    W = ($r.Right - $r.Left); H = ($r.Bottom - $r.Top)
                })
            }
        }
        return $true
    }
    [void][FileBoxGuardApi]::EnumWindows($callback, [IntPtr]::Zero)
    return $script:boxes
}

function Move-Box($hwnd, $left, $top, $width, $height) {
    return [FileBoxGuardApi]::SetWindowPos($hwnd, [IntPtr]::Zero, $left, $top, $width, $height, 0x0014)
}

function Get-Overlap($a, $b) {
    $ox = [Math]::Min($a.R, $b.R) - [Math]::Max($a.L, $b.L)
    $oy = [Math]::Min($a.B, $b.B) - [Math]::Max($a.T, $b.T)
    if ($ox -ge $OverlapX -and $oy -ge $OverlapY) { return @{ X = $ox; Y = $oy } }
    return $null
}

$size = @{}
$parked = @{}

Write-Log '文件收纳盒遮挡守护已启动'

while ($true) {
    try {
        $all = Get-Boxes
        $now = Get-Date
        # 是否“在屏幕上”不看坐标，而看它是否被本脚本挪走，兼容多显示器与自定义坐标
        $onScreen = @($all | Where-Object { -not $parked.ContainsKey($_.Hwnd.ToInt64()) })

        # 1) 恢复：原位置已经没人压住了，就挪回原坐标
        foreach ($key in @($parked.Keys)) {
            $p = $parked[$key]
            $origin = [pscustomobject]@{
                L = $p.L; T = $p.T
                R = ($p.L + $p.W); B = ($p.T + $p.H)
                W = $p.W; H = $p.H; Hwnd = $key
            }
            $covered = $false
            foreach ($box in $onScreen) {
                if ($box.Hwnd.ToInt64() -eq [int64]$key) { continue }
                if ($box.H -lt $ExpandedMin) { continue }
                if ((Get-Overlap $box $origin) -ne $null) { $covered = $true; break }
            }
            if (-not $covered) {
                $present = @($all | Where-Object { $_.Hwnd.ToInt64() -eq [int64]$key })
                if ($present.Count -gt 0) {
                    # 主程序自己已经把它放回原位了，就不再重复移动
                    if ([Math]::Abs($present[0].L - $p.L) -lt 60 -and [Math]::Abs($present[0].T - $p.T) -lt 60) {
                        $parked.Remove($key)
                        continue
                    }
                    [void](Move-Box $present[0].Hwnd $p.L $p.T $p.W $p.H)
                    Write-Log ('已放回 hwnd=' + $key + ' 到原位置 ' + $p.L + ',' + $p.T)
                }
                $parked.Remove($key)
            }
        }

        # 2) 触发：高度刚变大的盒子＝刚被展开，它压住的其它盒子整窗移出屏幕
        $growers = @()
        foreach ($box in $onScreen) {
            $kb = $box.Hwnd.ToInt64()
            $old = $size[$kb]
            if ($old -and ($box.H - $old.H) -ge $GrowMinPx) { $growers += $box }
            if (-not $old -or $old.W -ne $box.W -or $old.H -ne $box.H) {
                $size[$kb] = @{ W = $box.W; H = $box.H }
            }
        }

        foreach ($g in $growers) {
            $kg = $g.Hwnd.ToInt64()
            foreach ($box in $onScreen) {
                $kb = $box.Hwnd.ToInt64()
                if ($kb -eq $kg) { continue }
                if ($parked.ContainsKey($kb)) { continue }
                $ov = Get-Overlap $g $box
                if ($ov -eq $null) { continue }
                $parked[$kb] = @{ L = $box.L; T = $box.T; W = $box.W; H = $box.H }
                [void](Move-Box $box.Hwnd $ParkX $ParkY $box.W $box.H)
                Write-Log ('已隐藏 hwnd=' + $kb + '（hwnd=' + $kg + ' 展开后压住它，重叠 ' + $ov.X + 'x' + $ov.Y + 'px，原位置 ' + $box.L + ',' + $box.T + '）')
            }
        }
    } catch {
        Write-Log ('轮询异常: ' + $_.Exception.Message)
    }
    Start-Sleep -Milliseconds $PollMs
}
