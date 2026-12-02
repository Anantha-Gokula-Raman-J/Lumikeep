param([Parameter(Mandatory)][string]$Name, [string]$Process = 'Lumikeep.App', [int]$Retries = 8, [string]$SetText)
# With -SetText, types the value into the named text box instead of clicking it.
# Invokes (clicks) a Lumikeep Windows control by its UI Automation name (AutomationProperties.Name / text).
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
Add-Type @"
using System; using System.Runtime.InteropServices;
public static class Mouse { [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
  [DllImport("user32.dll")] public static extern void mouse_event(uint f, uint x, uint y, uint d, IntPtr e);
  [DllImport("user32.dll")] public static extern bool SetProcessDPIAware(); }
"@
[Mouse]::SetProcessDPIAware() | Out-Null  # UIA bounds are physical pixels
$p = Get-Process -Name $Process -ErrorAction SilentlyContinue | Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
if (-not $p) { Write-Error "window for $Process not found"; exit 1 }
$root = [System.Windows.Automation.AutomationElement]::FromHandle($p.MainWindowHandle)
$cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, $Name)
for ($i = 0; $i -lt $Retries; $i++) {
    # Prefer a real Button with that name (e.g. two elements are named "Back"; only one can be invoked).
    $btnCond = New-Object System.Windows.Automation.AndCondition($cond, (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Button)))
    $el = if ($PSBoundParameters.ContainsKey('SetText')) { $null } else { $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $btnCond) }
    if (-not $el) { $el = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond) }
    if ($el) {
        $pattern = $null
        if ($PSBoundParameters.ContainsKey('SetText')) {
            if ($el.TryGetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern, [ref]$pattern)) { $pattern.SetValue($SetText); Write-Host "typed into '$Name'"; exit 0 }
            Write-Error "'$Name' is not editable"; exit 1
        }
        if ($el.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern, [ref]$pattern)) { $pattern.Invoke(); Write-Host "invoked '$Name'"; exit 0 }
        if ($el.TryGetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern, [ref]$pattern)) { $pattern.Select(); Write-Host "selected '$Name'"; exit 0 }
        # No synthetic mouse clicks: they can land in other windows on the user's desktop.
        Write-Error "'$Name' exposes no Invoke/Select pattern (make it a real Button)"; exit 1
    }
    Start-Sleep -Milliseconds 1000
}
Write-Error "no element named '$Name'"; exit 1
