param([Parameter(Mandatory)][string]$Path, [string]$Process = 'Lumikeep.App')
# Fills the Windows "Open" file dialog that Lumikeep shows after "Open photo" and presses Open.
# Uses WM_SETTEXT / BM_CLICK on the dialog's own controls (the file-name box exposes no UIA ValuePattern
# and the Open button no InvokePattern) - no synthetic mouse clicks.
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
Add-Type @"
using System; using System.Runtime.InteropServices;
public static class LkDlg { [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern IntPtr SendMessage(IntPtr h, uint m, IntPtr w, string l);
 [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
 [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern IntPtr FindWindowEx(IntPtr p, IntPtr c, string cls, string t);
 [DllImport("user32.dll")] public static extern IntPtr GetDlgItem(IntPtr h, int id); }
"@
$A = [System.Windows.Automation.AutomationElement]
$p = Get-Process -Name $Process -ErrorAction SilentlyContinue | Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
if (-not $p) { Write-Error "window for $Process not found"; exit 1 }
$root = $A::FromHandle($p.MainWindowHandle)
$dlg = $null
for ($i = 0; $i -lt 10 -and -not $dlg; $i++) {
    $dlg = $root.FindFirst([System.Windows.Automation.TreeScope]::Children, (New-Object System.Windows.Automation.PropertyCondition($A::ClassNameProperty, '#32770')))
    if (-not $dlg) { Start-Sleep -Milliseconds 800 }
}
if (-not $dlg) { Write-Error 'Open dialog not found (invoke "Open photo" first)'; exit 1 }
$h = [IntPtr]$dlg.Current.NativeWindowHandle
$combo = [LkDlg]::GetDlgItem($h, 1148)
$edit = [LkDlg]::FindWindowEx([LkDlg]::FindWindowEx($combo, [IntPtr]::Zero, 'ComboBox', $null), [IntPtr]::Zero, 'Edit', $null)
if ($edit -eq [IntPtr]::Zero) { $edit = [LkDlg]::FindWindowEx($combo, [IntPtr]::Zero, 'Edit', $null) }
if ($edit -eq [IntPtr]::Zero) { Write-Error 'file name box not found'; exit 1 }
[LkDlg]::SendMessage($edit, 0x000C, [IntPtr]::Zero, (Resolve-Path $Path).Path) | Out-Null   # WM_SETTEXT
[LkDlg]::SendMessage([LkDlg]::GetDlgItem($h, 1), 0x00F5, [IntPtr]::Zero, [IntPtr]::Zero) | Out-Null  # BM_CLICK on Open
Write-Host "opened $Path"
