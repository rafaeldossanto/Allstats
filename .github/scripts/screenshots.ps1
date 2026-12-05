# Opens Allstats in demonstration mode (fictitious data only) and saves one screenshot per page.
# Runs on a throwaway GitHub Actions Windows runner: isolated settings folder, throwaway vault prefix, local MongoDB.
param(
    [Parameter(Mandatory)] [string] $Exe,
    [Parameter(Mandatory)] [string] $OutDir
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class Win32 {
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool MoveWindow(IntPtr h, int x, int y, int w, int ht, bool repaint);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
}
'@
[Win32]::SetProcessDPIAware() | Out-Null
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

function Save-Window([IntPtr] $handle, [string] $name) {
    [Win32]::SetForegroundWindow($handle) | Out-Null
    Start-Sleep -Milliseconds 500
    $r = New-Object Win32+RECT
    [Win32]::GetWindowRect($handle, [ref] $r) | Out-Null
    $w = $r.Right - $r.Left; $h = $r.Bottom - $r.Top
    $bmp = New-Object System.Drawing.Bitmap $w, $h
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen($r.Left, $r.Top, 0, 0, $bmp.Size)
    $bmp.Save((Join-Path $OutDir "$name.png"), [System.Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose(); $bmp.Dispose()
    Write-Host "Saved $name.png ($w x $h)"
}

$proc = Start-Process -FilePath $Exe -PassThru
$deadline = (Get-Date).AddSeconds(90)
while ($proc.MainWindowHandle -eq [IntPtr]::Zero) {
    if ((Get-Date) -gt $deadline) { throw 'The window did not open.' }
    Start-Sleep -Seconds 1
    $proc.Refresh()
}
$handle = $proc.MainWindowHandle
[Win32]::MoveWindow($handle, 0, 0, 1240, 800, $true) | Out-Null

# Wait for the navigation list (the "Ready" phase: connected and demo data seeded).
$root = [System.Windows.Automation.AutomationElement]::FromHandle($handle)
$listCond = New-Object System.Windows.Automation.PropertyCondition(
    [System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::List)
$itemCond = New-Object System.Windows.Automation.PropertyCondition(
    [System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::ListItem)
$items = $null
$deadline = (Get-Date).AddSeconds(120)
while ($true) {
    $nav = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $listCond)
    if ($nav) {
        $items = $nav.FindAll([System.Windows.Automation.TreeScope]::Children, $itemCond)
        if ($items.Count -ge 6 -and -not $nav.Current.IsOffscreen) { break }
    }
    if ((Get-Date) -gt $deadline) {
        Save-Window $handle 'timeout'
        throw 'The pages did not appear (still connecting or on another phase): see timeout.png.'
    }
    Start-Sleep -Seconds 2
}
Start-Sleep -Seconds 8   # first load and charts

$names = @('1-visao-geral', '2-financas', '3-ia', '4-sites', '5-saude', '6-configuracoes')
for ($i = 0; $i -lt $names.Count; $i++) {
    $pattern = $items[$i].GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern)
    $pattern.Select()
    Start-Sleep -Seconds 4
    Save-Window $handle $names[$i]
}

# The workouts section of the health page, at the bottom of its scroll.
$items[4].GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
Start-Sleep -Seconds 3
$scrollCond = New-Object System.Windows.Automation.PropertyCondition(
    [System.Windows.Automation.AutomationElement]::IsScrollPatternAvailableProperty, $true)
$scrolled = $false
foreach ($candidate in $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $scrollCond)) {
    $scroll = $candidate.GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern)
    if ($scroll.Current.VerticallyScrollable -and -not $candidate.Current.IsOffscreen) {
        $scroll.SetScrollPercent([System.Windows.Automation.ScrollPattern]::NoScroll, 100)
        $scrolled = $true
        break
    }
}
if ($scrolled) {
    Start-Sleep -Seconds 2
    Save-Window $handle '5b-saude-treinos'
} else {
    Write-Warning 'The health page did not scroll.'
}

# The activity calendar on the overview, scrolled up to the top of the window: tokens, then spending (its money icon).
$items[0].GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
Start-Sleep -Seconds 2
$overviewScroll = $null
foreach ($candidate in $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $scrollCond)) {
    $pattern = $candidate.GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern)
    if ($pattern.Current.VerticallyScrollable -and -not $candidate.Current.IsOffscreen) { $overviewScroll = $pattern; break }
}
$nameCond = New-Object System.Windows.Automation.PropertyCondition(
    [System.Windows.Automation.AutomationElement]::NameProperty, 'Gastos em dinheiro')
$money = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $nameCond)
if ($money) {
    if ($overviewScroll) {
        $windowTop = $root.Current.BoundingRectangle.Top
        for ($percent = 0; $percent -le 100; $percent += 4) {
            $overviewScroll.SetScrollPercent([System.Windows.Automation.ScrollPattern]::NoScroll, $percent)
            Start-Sleep -Milliseconds 300
            if (($money.Current.BoundingRectangle.Top - $windowTop) -lt 270) { break }
        }
        Start-Sleep -Seconds 1
        Save-Window $handle '1d-visao-geral-atividade'
    }
    $money.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    Start-Sleep -Seconds 2
    Save-Window $handle '1b-visao-geral-gastos'
    if ($overviewScroll) {
        $overviewScroll.SetScrollPercent([System.Windows.Automation.ScrollPattern]::NoScroll, 0)
        Start-Sleep -Seconds 1
    }
} else {
    Write-Warning 'The money icon of the activity calendar was not found.'
}

# An alert on the overview with its explanation open ("Ver detalhes").
$detailsCond = New-Object System.Windows.Automation.PropertyCondition(
    [System.Windows.Automation.AutomationElement]::NameProperty, 'Ver detalhes')
$details = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $detailsCond)
if ($details) {
    try { $details.GetCurrentPattern([System.Windows.Automation.ScrollItemPattern]::Pattern).ScrollIntoView() } catch { }
    $details.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Seconds 2
    Save-Window $handle '1c-visao-geral-aviso'
} else {
    Write-Warning 'No alert with details was found on the overview.'
}

Stop-Process -Id $proc.Id -Force
