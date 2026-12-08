$ErrorActionPreference = 'Continue'
Add-Type -AssemblyName System.Drawing
Add-Type @"
using System;
using System.Runtime.InteropServices;
public class Win32Api2 {
  [StructLayout(LayoutKind.Sequential)]
  public struct RECT { public int Left, Top, Right, Bottom; }
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
  [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);
}
"@

$exe = 'Z:\文档\deepseek-harness\default-workspace\dji-4g-toolbox\DJI 4G 助手.exe'
$dir = 'Z:\文档\deepseek-harness\default-workspace\dji-4g-toolbox\build\shots'
New-Item -ItemType Directory -Force -Path $dir | Out-Null

function Capture($tab, $name) {
    Remove-Item "$env:TEMP\o.txt","$env:TEMP\e.txt" -ErrorAction SilentlyContinue
    $p = Start-Process -FilePath $exe -ArgumentList '--tab', "$tab" -RedirectStandardOutput "$env:TEMP\o.txt" -RedirectStandardError "$env:TEMP\e.txt" -PassThru
    Start-Sleep -Seconds 15
    $p.Refresh()
    if ($p.HasExited) { "tab$tab EXITED code=$($p.ExitCode)"; return }
    if ($p.MainWindowHandle -eq [IntPtr]::Zero) { "tab$tab NO WINDOW"; Stop-Process -Id $p.Id -Force; return }

    $r = New-Object Win32Api2+RECT
    [void][Win32Api2]::GetWindowRect($p.MainWindowHandle, [ref]$r)
    $w = $r.Right - $r.Left; $h = $r.Bottom - $r.Top
    $bmp = New-Object System.Drawing.Bitmap $w, $h
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $hdc = $g.GetHdc()
    $ok = [Win32Api2]::PrintWindow($p.MainWindowHandle, $hdc, 2)
    $g.ReleaseHdc($hdc)
    $g.Dispose()
    $path = Join-Path $dir $name
    $bmp.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    "tab$tab saved=$ok $path ($w x $h)"
    Stop-Process -Id $p.Id -Force
    $p.WaitForExit(4000) | Out-Null
    Start-Sleep -Milliseconds 800
}

Capture 0 '1-status.png'
Capture 1 '2-sms.png'
Capture 2 '3-driver.png'
"done"
