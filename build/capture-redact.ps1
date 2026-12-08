$ErrorActionPreference = 'Continue'
Add-Type -AssemblyName System.Drawing
Add-Type @"
using System;
using System.Text;
using System.Runtime.InteropServices;
public class Cap2 {
  [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr v);
  public delegate bool EnumProc(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr l);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
  [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
  [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr h, out RECT r);
  [DllImport("user32.dll")] public static extern bool ClientToScreen(IntPtr h, ref POINT p);
  [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr dc, uint f);
  [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr h, EnumProc cb, IntPtr l);
  [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
  public static IntPtr ByText(IntPtr parent, string text) {
    IntPtr f = IntPtr.Zero;
    EnumChildWindows(parent, delegate(IntPtr h, IntPtr l) {
      var sb = new StringBuilder(256); GetWindowText(h, sb, 256);
      if (sb.ToString() == text) { f = h; return false; }
      return true;
    }, IntPtr.Zero);
    return f;
  }
  public static IntPtr Top(string title) {
    IntPtr f = IntPtr.Zero;
    EnumWindows(delegate(IntPtr h, IntPtr l) {
      var sb = new StringBuilder(256); GetWindowText(h, sb, 256);
      if (sb.ToString() == title) { f = h; return false; }
      return true;
    }, IntPtr.Zero);
    return f;
  }
}
"@
[void][Cap2]::SetProcessDpiAwarenessContext([IntPtr](-4))

$exe = 'Z:\文档\deepseek-harness\default-workspace\dji-4g-toolbox\DJI 4G 助手.exe'
$out = 'Z:\文档\deepseek-harness\default-workspace\dji-4g-toolbox\build\shots'

# 设计坐标（96 DPI）下的敏感字段矩形：x,y,w,h
$sensitive = @(
    @(628, 140, 240, 32),   # 手机号码
    @(628, 228, 320, 30),   # IMSI
    @(628, 260, 320, 30),   # ICCID
    @(628, 292, 320, 30)    # IMEI
)

$maskFill = [System.Drawing.Color]::FromArgb(255, 17, 21, 29)
$maskText = [System.Drawing.Color]::FromArgb(255, 120, 128, 145)

function Capture([int]$tab, [string]$name, [bool]$mask, [bool]$connect) {
    Get-Process | Where-Object { $_.ProcessName -like '*DJI*' } | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 2
    $p = Start-Process -FilePath $exe -ArgumentList '--tab', "$tab" -RedirectStandardOutput "$env:TEMP\c.txt" -RedirectStandardError "$env:TEMP\ce.txt" -PassThru
    $h = [IntPtr]::Zero
    for ($i = 0; $i -lt 50; $i++) { Start-Sleep -Milliseconds 400; $h = [Cap2]::Top('DJI 4G 助手'); if ($h -ne [IntPtr]::Zero) { break } }
    if ($h -eq [IntPtr]::Zero) { "tab$tab NO WINDOW"; if (-not $p.HasExited) { Stop-Process -Id $p.Id -Force }; return }
    Start-Sleep -Seconds 6

    if ($connect) {
        $btn = [Cap2]::ByText($h, '开启网络')
        if ($btn -ne [IntPtr]::Zero) {
            [void][Cap2]::SendMessage($btn, 0x00F5, [IntPtr]::Zero, [IntPtr]::Zero)
            Start-Sleep -Seconds 14
        } else {
            "  未找到开启网络按钮"
        }
    }

    $wr = New-Object Cap2+RECT
    $cr = New-Object Cap2+RECT
    [void][Cap2]::GetWindowRect($h, [ref]$wr)
    [void][Cap2]::GetClientRect($h, [ref]$cr)
    $pt = New-Object Cap2+POINT
    $pt.X = 0; $pt.Y = 0
    [void][Cap2]::ClientToScreen($h, [ref]$pt)
    $ncX = $pt.X - $wr.L
    $ncY = $pt.Y - $wr.T
    $scale = ($cr.R - $cr.L) / 1000.0   # 客户区宽 / 设计宽

    $w = $wr.R - $wr.L; $hh = $wr.B - $wr.T
    $bmp = New-Object System.Drawing.Bitmap $w, $hh
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $dc = $g.GetHdc()
    $ok = [Cap2]::PrintWindow($h, $dc, 2)
    $g.ReleaseHdc($dc)
    $g.Dispose()

    if ($mask) {
        $g2 = [System.Drawing.Graphics]::FromImage($bmp)
        $g2.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
        $brush = New-Object System.Drawing.SolidBrush $maskFill
        $font = New-Object System.Drawing.Font('Microsoft YaHei UI', 9)
        $tb = New-Object System.Drawing.SolidBrush $maskText
        foreach ($r in $sensitive) {
            $x = [int]($ncX + $r[0] * $scale)
            $y = [int]($ncY + $r[1] * $scale)
            $rw = [int]($r[2] * $scale)
            $rh = [int]($r[3] * $scale)
            $g2.FillRectangle($brush, $x, $y, $rw, $rh)
            $g2.DrawString('已隐藏', $font, $tb, [float]($x + 4), [float]($y + 2))
        }
        $g2.Dispose()
        $brush.Dispose(); $tb.Dispose(); $font.Dispose()
    }

    $bmp.Save((Join-Path $out $name), [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    "tab$tab -> $name ($w x $hh, nc=$ncX,$ncY scale=$scale)"
    if (-not $p.HasExited) { Stop-Process -Id $p.Id -Force }
    Start-Sleep -Seconds 1
}

Capture 0 '1-status.png' $true $true
Capture 1 '2-sms.png' $false $false
Capture 2 '3-driver.png' $false $false
"done"
