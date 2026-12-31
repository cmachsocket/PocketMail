<#
.SYNOPSIS
  UI Automation helpers for locally deployed UWP apps (x86) and VS2015 native dialogs.

.DESCRIPTION
  Dot-source this file BEFORE loading System.Windows.Forms/UIA or using screen coordinates:
      . .\ui-automation-helpers.ps1
  It calls SetProcessDPIAware() at load time (150% scaling safe), loads UIA assemblies and
  defines helper functions:

    Initialize-UiAutomation
    Get-AppWindow       -Title <regex> [-TimeoutSeconds]
    Find-ElementById / Wait-ElementById
    Find-ElementByName / Wait-ElementByName
    Get-ElementTexts    -Root
    Wait-ForText / Wait-NoText
    Set-ElementText     -Element|-Id -Root -Text
    Invoke-Element / Invoke-ButtonByName
    Select-ComboItem    -Root -ComboId -ItemName
    Get-ComboSelectedName -Root -ComboId
    Toggle-CheckBoxById -Root -Id
    Click-Element       -Element [-Window]
    Click-Text          -Root -Text [-Window] [-TimeoutSeconds]
    Save-Screenshot     -Path
    VS2015 native #32770 dialogs:
    Get-NativeDialogs   -ProcessId
    Invoke-NativeDialogButton -ProcessId -TextContains '全是'

  Notes:
  - Every .ps1 containing Chinese literals must be UTF-8 with BOM for Windows PowerShell 5.1.
  - ListView rows with IsItemClickEnabled need real mouse clicks (Click-Element/Click-Text).
  - Poll with Wait-* functions; do not rely on fixed sleeps for async UWP UI.
#>

Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing

if (-not ('W10mUiNative' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

public static class W10mUiNative
{
    public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int X, int Y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint dwFlags, uint dx, uint dy, uint dwData, UIntPtr dwExtraInfo);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr hWndParent, EnumWindowsProc lpEnumFunc, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr SendMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

    private const uint BM_CLICK = 0x00F5;

    public static string ClassOf(IntPtr h)
    {
        StringBuilder sb = new StringBuilder(256);
        GetClassName(h, sb, sb.Capacity);
        return sb.ToString();
    }

    public static string TextOf(IntPtr h)
    {
        StringBuilder sb = new StringBuilder(1024);
        GetWindowText(h, sb, sb.Capacity);
        return sb.ToString();
    }

    public static string[] GetDialogs(int pid)
    {
        List<string> result = new List<string>();
        EnumWindows(delegate(IntPtr h, IntPtr l)
        {
            uint wpid;
            GetWindowThreadProcessId(h, out wpid);
            if ((int)wpid != pid) return true;
            string cls = ClassOf(h);
            if (cls == "#32770")
            {
                result.Add(h.ToInt64().ToString() + "|" + cls + "|" + TextOf(h));
            }
            return true;
        }, IntPtr.Zero);
        return result.ToArray();
    }

    public static string[] GetDialogButtons(IntPtr dialog)
    {
        List<string> result = new List<string>();
        EnumChildWindows(dialog, delegate(IntPtr h, IntPtr l)
        {
            string cls = ClassOf(h);
            if (cls.IndexOf("Button", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                result.Add(h.ToInt64().ToString() + "|" + TextOf(h));
            }
            return true;
        }, IntPtr.Zero);
        return result.ToArray();
    }

    // Clicks the button whose text contains 'textContains' inside any #32770 dialog owned by pid.
    // Returns "OK|button text|dialog title" on success, or "NOTFOUND|..." with details.
    public static string ClickDialogButton(int pid, string textContains)
    {
        IntPtr targetDialog = IntPtr.Zero;
        IntPtr targetButton = IntPtr.Zero;
        string targetText = "";
        string dialogTitle = "";

        EnumWindows(delegate(IntPtr h, IntPtr l)
        {
            uint wpid;
            GetWindowThreadProcessId(h, out wpid);
            if ((int)wpid != pid) return true;
            if (ClassOf(h) != "#32770") return true;

            IntPtr found = IntPtr.Zero;
            string foundText = "";
            EnumChildWindows(h, delegate(IntPtr c, IntPtr l2)
            {
                string cls = ClassOf(c);
                if (cls.IndexOf("Button", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    string t = TextOf(c);
                    if (t.IndexOf(textContains, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        found = c;
                        foundText = t;
                        return false;
                    }
                }
                return true;
            }, IntPtr.Zero);

            if (found != IntPtr.Zero)
            {
                targetDialog = h;
                targetButton = found;
                targetText = foundText;
                dialogTitle = TextOf(h);
                return false;
            }
            return true;
        }, IntPtr.Zero);

        if (targetButton == IntPtr.Zero)
        {
            return "NOTFOUND|no #32770 dialog of pid " + pid + " has a button containing [" + textContains + "]";
        }
        SendMessage(targetButton, BM_CLICK, IntPtr.Zero, IntPtr.Zero);
        return "OK|" + targetText + "|" + dialogTitle;
    }
}
'@
}

function Initialize-UiAutomation {
    [void][W10mUiNative]::SetProcessDPIAware()
}

# Make DPI awareness active as soon as this file is dot-sourced (must happen before UIA/Forms use).
Initialize-UiAutomation

function New-UiPropertyCondition {
    param([System.Windows.Automation.AutomationProperty]$Property, $Value)
    return New-Object System.Windows.Automation.PropertyCondition($Property, $Value)
}

function Get-UiDescendants {
    param([System.Windows.Automation.AutomationElement]$Root)
    if ($null -eq $Root) { return @() }
    $col = $Root.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
    $list = New-Object System.Collections.Generic.List[System.Windows.Automation.AutomationElement]
    foreach ($e in $col) { $list.Add($e) }
    return $list
}

function Get-AppWindow {
    param(
        [Parameter(Mandatory = $true)][string]$Title,
        [int]$TimeoutSeconds = 60
    )
    $root = [System.Windows.Automation.AutomationElement]::RootElement
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        $windows = $root.FindAll([System.Windows.Automation.TreeScope]::Children, [System.Windows.Automation.Condition]::TrueCondition)
        $fallback = $null
        foreach ($w in $windows) {
            try {
                if ($w.Current.ControlType -ne [System.Windows.Automation.ControlType]::Window) { continue }
                if ($w.Current.Name -match $Title) {
                    if ($w.Current.ClassName -eq 'ApplicationFrameWindow') { return $w }
                    if ($null -eq $fallback) { $fallback = $w }
                }
            }
            catch { }
        }
        if ($null -ne $fallback) { return $fallback }
        Start-Sleep -Milliseconds 250
    }
    throw ("App window not found within {0}s (title regex: {1})" -f $TimeoutSeconds, $Title)
}

function Find-ElementById {
    param([System.Windows.Automation.AutomationElement]$Root, [string]$Id)
    $cond = New-UiPropertyCondition ([System.Windows.Automation.AutomationElement]::AutomationIdProperty) $Id
    return $Root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
}

function Find-ElementByName {
    param([System.Windows.Automation.AutomationElement]$Root, [string]$Name, [System.Windows.Automation.ControlType]$ControlType = $null)
    if ($null -ne $ControlType) {
        $c1 = New-UiPropertyCondition ([System.Windows.Automation.AutomationElement]::NameProperty) $Name
        $c2 = New-UiPropertyCondition ([System.Windows.Automation.AutomationElement]::ControlTypeProperty) $ControlType
        $cond = New-Object System.Windows.Automation.AndCondition($c1, $c2)
    }
    else {
        $cond = New-UiPropertyCondition ([System.Windows.Automation.AutomationElement]::NameProperty) $Name
    }
    return $Root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
}

function Wait-ElementById {
    param([System.Windows.Automation.AutomationElement]$Root, [string]$Id, [int]$TimeoutSeconds = 10)
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    do {
        $e = Find-ElementById -Root $Root -Id $Id
        if ($null -ne $e) { return $e }
        Start-Sleep -Milliseconds 150
    } while ((Get-Date) -lt $deadline)
    throw ("Element with AutomationId '{0}' not found within {1}s" -f $Id, $TimeoutSeconds)
}

function Wait-ElementByName {
    param([System.Windows.Automation.AutomationElement]$Root, [string]$Name, [System.Windows.Automation.ControlType]$ControlType = $null, [int]$TimeoutSeconds = 10)
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    do {
        $e = Find-ElementByName -Root $Root -Name $Name -ControlType $ControlType
        if ($null -ne $e) { return $e }
        Start-Sleep -Milliseconds 150
    } while ((Get-Date) -lt $deadline)
    throw ("Element with Name '{0}' not found within {1}s" -f $Name, $TimeoutSeconds)
}

function Get-ElementTexts {
    param([System.Windows.Automation.AutomationElement]$Root)
    $result = New-Object System.Collections.Generic.List[string]
    foreach ($e in (Get-UiDescendants -Root $Root)) {
        try {
            if ($e.Current.ControlType -eq [System.Windows.Automation.ControlType]::Text) {
                $n = $e.Current.Name
                if ($n) { $result.Add($n) }
            }
        }
        catch { }
    }
    return $result.ToArray()
}

function Wait-ForText {
    param([System.Windows.Automation.AutomationElement]$Root, [string]$Pattern, [int]$TimeoutSeconds = 10)
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    do {
        $texts = Get-ElementTexts -Root $Root
        foreach ($t in $texts) { if ($t -match $Pattern) { return $true } }
        Start-Sleep -Milliseconds 200
    } while ((Get-Date) -lt $deadline)
    return $false
}

function Wait-NoText {
    param([System.Windows.Automation.AutomationElement]$Root, [string]$Pattern, [int]$TimeoutSeconds = 10)
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    do {
        $texts = Get-ElementTexts -Root $Root
        $hit = $false
        foreach ($t in $texts) { if ($t -match $Pattern) { $hit = $true; break } }
        if (-not $hit) { return $true }
        Start-Sleep -Milliseconds 200
    } while ((Get-Date) -lt $deadline)
    return $false
}

function Set-ElementText {
    param([System.Windows.Automation.AutomationElement]$Element, [string]$Text)
    $vp = $Element.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
    $vp.SetValue($Text)
}

function Invoke-Element {
    param([System.Windows.Automation.AutomationElement]$Element)
    $ip = $Element.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)
    $ip.Invoke()
}

function Invoke-ButtonByName {
    param([System.Windows.Automation.AutomationElement]$Root, [string]$Name, [int]$TimeoutSeconds = 10)
    $btn = Wait-ElementByName -Root $Root -Name $Name -ControlType ([System.Windows.Automation.ControlType]::Button) -TimeoutSeconds $TimeoutSeconds
    Invoke-Element -Element $btn
}

function Select-ComboItem {
    param(
        [System.Windows.Automation.AutomationElement]$Root,
        [string]$ComboId,
        [string]$ItemName,
        [int]$TimeoutSeconds = 10
    )
    $combo = Wait-ElementById -Root $Root -Id $ComboId -TimeoutSeconds $TimeoutSeconds
    $ec = $combo.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
    if ($ec.Current.ExpandCollapseState -ne [System.Windows.Automation.ExpandCollapseState]::Expanded) {
        $ec.Expand()
        Start-Sleep -Milliseconds 200
    }
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    $item = $null
    do {
        $cond = New-Object System.Windows.Automation.AndCondition(
            (New-UiPropertyCondition ([System.Windows.Automation.AutomationElement]::ControlTypeProperty) ([System.Windows.Automation.ControlType]::ListItem)),
            (New-UiPropertyCondition ([System.Windows.Automation.AutomationElement]::NameProperty) $ItemName))
        $item = $Root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
        if ($null -eq $item) { Start-Sleep -Milliseconds 150 }
    } while ($null -eq $item -and (Get-Date) -lt $deadline)

    if ($null -eq $item) {
        try { $ec.Collapse() } catch { }
        throw ("ComboBox item '{0}' not found in ComboBox '{1}'" -f $ItemName, $ComboId)
    }
    $sip = $item.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern)
    $sip.Select()
    Start-Sleep -Milliseconds 120
    try { $ec.Collapse() } catch { }
    Start-Sleep -Milliseconds 120
}

function Get-ComboSelectedName {
    param([System.Windows.Automation.AutomationElement]$Root, [string]$ComboId)
    $combo = Find-ElementById -Root $Root -Id $ComboId
    if ($null -eq $combo) { return $null }
    foreach ($d in (Get-UiDescendants -Root $combo)) {
        try {
            if ($d.Current.ControlType -eq [System.Windows.Automation.ControlType]::ListItem) {
                $sip = $d.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern)
                if ($sip.Current.IsSelected) { return $d.Current.Name }
            }
        }
        catch { }
    }
    return $null
}

function Toggle-CheckBoxById {
    param([System.Windows.Automation.AutomationElement]$Root, [string]$Id, [int]$TimeoutSeconds = 10)
    $cb = Wait-ElementById -Root $Root -Id $Id -TimeoutSeconds $TimeoutSeconds
    $tp = $cb.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
    $tp.Toggle()
}

function Click-Element {
    param(
        [System.Windows.Automation.AutomationElement]$Element,
        [System.Windows.Automation.AutomationElement]$Window = $null,
        [int]$SettleMs = 120
    )
    if ($null -ne $Window) {
        try { [void][W10mUiNative]::SetForegroundWindow([IntPtr]$Window.Current.NativeWindowHandle) } catch { }
        Start-Sleep -Milliseconds $SettleMs
    }
    $rect = $Element.Current.BoundingRectangle
    if ($rect.IsEmpty -or $rect.Width -le 0 -or $rect.Height -le 0) {
        throw 'Element has an empty BoundingRectangle (not on screen / virtualized). Scroll it into view first.'
    }
    $x = [int]($rect.X + $rect.Width / 2)
    $y = [int]($rect.Y + $rect.Height / 2)
    if (-not [W10mUiNative]::SetCursorPos($x, $y)) { throw "SetCursorPos failed at $x,$y" }
    Start-Sleep -Milliseconds 80
    [W10mUiNative]::mouse_event(0x0002, 0, 0, 0, [UIntPtr]::Zero)  # LEFTDOWN
    Start-Sleep -Milliseconds 40
    [W10mUiNative]::mouse_event(0x0004, 0, 0, 0, [UIntPtr]::Zero)  # LEFTUP
    Start-Sleep -Milliseconds $SettleMs
}

function Click-Text {
    param(
        [System.Windows.Automation.AutomationElement]$Root,
        [string]$Text,
        [System.Windows.Automation.AutomationElement]$Window = $null,
        [int]$TimeoutSeconds = 10,
        [switch]$Contains
    )
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    do {
        $target = $null
        foreach ($e in (Get-UiDescendants -Root $Root)) {
            try {
                if ($e.Current.ControlType -ne [System.Windows.Automation.ControlType]::Text) { continue }
                $n = $e.Current.Name
                if (-not $n) { continue }
                if ($Contains) { if ($n -like ("*" + $Text + "*")) { $target = $e; break } }
                elseif ($n -eq $Text) { $target = $e; break }
            }
            catch { }
        }
        if ($null -ne $target) {
            try {
                Click-Element -Element $target -Window $Window
                return $target
            }
            catch { }
        }
        Start-Sleep -Milliseconds 200
    } while ((Get-Date) -lt $deadline)
    throw ("No Text element '{0}' could be clicked within {1}s" -f $Text, $TimeoutSeconds)
}

function Save-Screenshot {
    param([Parameter(Mandatory = $true)][string]$Path)
    $dir = Split-Path -Parent $Path
    if ($dir -and -not (Test-Path -LiteralPath $dir)) { [void](New-Item -ItemType Directory -Path $dir -Force) }
    $bounds = [System.Windows.Forms.SystemInformation]::VirtualScreen
    $bmp = New-Object System.Drawing.Bitmap($bounds.Width, $bounds.Height)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    try {
        $g.CopyFromScreen($bounds.Location, [System.Drawing.Point]::Empty, $bounds.Size)
        $bmp.Save($Path, [System.Drawing.Imaging.ImageFormat]::Png)
    }
    finally {
        $g.Dispose()
        $bmp.Dispose()
    }
    return $Path
}

function Get-NativeDialogs {
    param([Parameter(Mandatory = $true)][int]$ProcessId)
    return [W10mUiNative]::GetDialogs($ProcessId)
}

function Invoke-NativeDialogButton {
    param(
        [Parameter(Mandatory = $true)][int]$ProcessId,
        [Parameter(Mandatory = $true)][string]$TextContains
    )
    return [W10mUiNative]::ClickDialogButton($ProcessId, $TextContains)
}
