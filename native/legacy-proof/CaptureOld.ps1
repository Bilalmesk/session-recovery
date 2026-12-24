#requires -Version 5.1
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
function Check([bool]$ok,[int]$stage){if(!$ok){throw "W08 Failure $stage"}}
function WaitFor([scriptblock]$test,[int]$stage,[int]$seconds=45){
    $until=(Get-Date).AddSeconds($seconds)
    do {
        try { $value=& $test; if($value){return $value} }
        catch [System.Windows.Automation.ElementNotAvailableException] {}
        Start-Sleep -Milliseconds 200
    } while((Get-Date) -lt $until)
    throw "W08 Failure $stage"
}
function Root($proc){
    $proc.Refresh()
    if($proc.HasExited -or $proc.MainWindowHandle -eq 0){return}
    $r=[System.Windows.Automation.AutomationElement]::FromHandle($proc.MainWindowHandle)
    if($r.Current.ProcessId -eq $proc.Id){return $r}
}
function All($root){
    if($null -ne $root){$root.FindAll([System.Windows.Automation.TreeScope]::Descendants,[System.Windows.Automation.Condition]::TrueCondition)}
}
function ByName($proc,[string]$name,[bool]$enabled=$false){
    foreach($e in @(All (Root $proc))){
        if($e.Current.Name -ceq $name -and $e.Current.ProcessId -eq $proc.Id -and !$e.Current.IsOffscreen -and (!$enabled -or $e.Current.IsEnabled)){
            return $e
        }
    }
}
function ById($proc,[string]$id,[bool]$review=$false){
    $r=Root $proc
    if(!$r){return}
    $roots=@($r)
    if($review){
        $condition=[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ProcessIdProperty,$proc.Id)
        # Process.MainWindowHandle may become the newly activated Restore window.
        # Search every owned top-level window for the review-only AutomationId.
        $roots=@([System.Windows.Automation.AutomationElement]::RootElement.FindAll([System.Windows.Automation.TreeScope]::Children,$condition))
    }
    foreach($w in $roots){
        $condition=[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::AutomationIdProperty,$id)
        $e=$w.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$condition)
        if($e -and $e.Current.ProcessId -eq $proc.Id -and (!$review -or !$e.Current.IsOffscreen)){return $e}
    }
}
function LegacyCaptureButton($proc){
    $proc.Refresh()
    if($proc.HasExited -or !$proc.MainWindowHandle){return}
    $h=[W08Mouse]::FindButton($proc.MainWindowHandle,$proc.Id)
    if($h -ne [IntPtr]::Zero){return $h}
}
function LegacyClick($proc,$button){
    $proc.Refresh()
    Check ([W08Mouse]::Activate($proc.MainWindowHandle,$proc.Id)) 80
    Check ([W08Mouse]::ClickButton($proc.MainWindowHandle,$proc.Id,$button)) 82
}
function InvokeControl($e,[int]$owner,[int]$stage){
    Check ($null -ne $e -and $e.Current.ProcessId -eq $owner -and $e.Current.IsEnabled) $stage
    $pattern=$null
    Check ($e.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern,[ref]$pattern)) $stage
    $pattern.Invoke()
}
function Click($proc,[string]$id,[int]$stage,[bool]$review=$false){
    $e=WaitFor { $v=ById $proc $id $review; if($v -and $v.Current.IsEnabled){$v} } $stage
    if($id -like 'DesktopNav*'){
        $selection=$null
        if($e.TryGetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern,[ref]$selection)){$selection.Select();return}
    }
    InvokeControl $e $proc.Id $stage
}
function SelectRow($proc,$list,[string]$label,[int]$stage){
    $row=WaitFor {
        foreach($e in @(All $list)){
            if($e.Current.ProcessId -ne $proc.Id -or $e.Current.Name.IndexOf($label,[StringComparison]::OrdinalIgnoreCase) -lt 0){continue}
            $v=$e
            while($v -and !$v.Equals($list)){
                $pattern=$null
                if($v.TryGetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern,[ref]$pattern)){return $pattern}
                $v=[System.Windows.Automation.TreeWalker]::ControlViewWalker.GetParent($v)
            }
        }
    } $stage
    $row.Select()
}
function Inventory([string]$root){
    Check (Test-Path -LiteralPath $root -PathType Container) 70
    $entries=New-Object 'System.Collections.Generic.List[string]'
    function AddPath([string]$path){
        $f=Get-Item -LiteralPath $path -Force
        Check (!(($f.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0)) 71
        $rel=$path.Substring($root.Length)
        if($f.PSIsContainer){
            $entries.Add(('D|{0}|{1}' -f $rel,$f.LastWriteTimeUtc.Ticks))
            foreach($child in @(Get-ChildItem -LiteralPath $path -Force | Sort-Object Name)){AddPath $child.FullName}
        } else {
            $stream=[IO.File]::OpenRead($path)
            $sha=[Security.Cryptography.SHA256]::Create()
            try {$digest=[BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-','')}
            finally {$stream.Dispose();$sha.Dispose()}
            $entries.Add(('F|{0}|{1}|{2}|{3}' -f $rel,$f.Length,$f.LastWriteTimeUtc.Ticks,$digest))
        }
    }
    AddPath $root
    return ($entries -join [Environment]::NewLine)
}
function CloseOwned($proc){
    if($proc -and !$proc.HasExited){
        [void]$proc.CloseMainWindow()
        if(!$proc.WaitForExit(15000)){Stop-Process -Id $proc.Id -Force; return $false}
    }
    return $true
}
$old=$null;$native=$null;$fixture=$null;$reopened=$null
try{
    Check ($env:SR_DISPOSABLE_DESKTOP -ceq '1' -and $env:USERNAME -cmatch '^srLab[0-9a-f]{8}$' -and $env:GITHUB_ACTIONS -ceq 'true') 11
    Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,WindowsBase
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class W08Mouse {
    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X,Y; }
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h,out uint id);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(POINT p);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h,uint flags);
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x,int y);
    [DllImport("user32.dll")] static extern void mouse_event(uint f,uint x,uint y,uint data,UIntPtr info);
    [StructLayout(LayoutKind.Sequential)] struct RECT {public int L,T,R,B;}
    delegate bool ChildCallback(IntPtr h,IntPtr p);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr h,ChildCallback callback,IntPtr p);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr h,System.Text.StringBuilder b,int n);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr SendMessageTimeout(IntPtr h,uint msg,UIntPtr w,System.Text.StringBuilder l,uint flags,uint ms,out UIntPtr result);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsWindowEnabled(IntPtr h);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h,out RECT r);
    static bool IsCapture(IntPtr h,int pid){
        if(!Owner(h,pid)||!IsWindowVisible(h)||!IsWindowEnabled(h))return false;
        var type=new System.Text.StringBuilder(256);
        if(GetClassName(h,type,type.Capacity)==0||type.ToString().IndexOf("BUTTON",StringComparison.OrdinalIgnoreCase)<0)return false;
        var text=new System.Text.StringBuilder(256); UIntPtr result;
        if(SendMessageTimeout(h,13,(UIntPtr)text.Capacity,text,2,500,out result)==IntPtr.Zero)return false;
        return text.ToString().Replace("&","").Trim().Equals("Capture now",StringComparison.OrdinalIgnoreCase);
    }
    public static IntPtr FindButton(IntPtr root,int pid){
        if(!Owner(root,pid))return IntPtr.Zero;
        IntPtr found=IntPtr.Zero;
        EnumChildWindows(root,(h,p)=>{if(!IsCapture(h,pid))return true;found=h;return false;},IntPtr.Zero);
        return found;
    }
    public static bool ClickButton(IntPtr root,int pid,IntPtr button){
        RECT r;
        if(!IsCapture(button,pid)||GetAncestor(button,2)!=root||!GetWindowRect(button,out r)||r.R-r.L<10||r.B-r.T<10)return false;
        return Click(root,pid,(r.L+r.R)/2,(r.T+r.B)/2);
    }
    static bool Owner(IntPtr h,int pid) { uint id; return h!=IntPtr.Zero && GetWindowThreadProcessId(h,out id)!=0 && id==(uint)pid; }
    public static bool Activate(IntPtr h,int pid) {
        if(!Owner(h,pid))return false;
        SetForegroundWindow(h); System.Threading.Thread.Sleep(200);
        return GetForegroundWindow()==h;
    }
    public static bool Click(IntPtr h,int pid,int x,int y) {
        var hit=WindowFromPoint(new POINT{X=x,Y=y});
        if(GetForegroundWindow()!=h || !Owner(hit,pid) || GetAncestor(hit,2)!=h || !SetCursorPos(x,y))return false;
        hit=WindowFromPoint(new POINT{X=x,Y=y});
        if(GetForegroundWindow()!=h || !Owner(hit,pid) || GetAncestor(hit,2)!=h)return false;
        mouse_event(2,0,0,0,UIntPtr.Zero); mouse_event(4,0,0,0,UIntPtr.Zero); return true;
    }
}
'@
    $legacy=Join-Path $env:LOCALAPPDATA 'SessionRecovery'
    $profile=Join-Path $env:LOCALAPPDATA 'Bilalmesk\Session Recovery Studio 5.3 Data'
    Check (!(Test-Path -LiteralPath $legacy) -and !(Test-Path -LiteralPath $profile)) 12
    $portable=$env:SR_PORTABLE_ROOT
    Check (!$([string]::IsNullOrWhiteSpace($portable)) -and $portable.StartsWith($env:TEMP+'\',[StringComparison]::OrdinalIgnoreCase)) 13
    $fixtureRoot=Join-Path $env:TEMP 'owned restore fixture'
    Check (!(Test-Path -LiteralPath $fixtureRoot)) 13
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'smoke') -Destination $fixtureRoot -Recurse
    $target=Join-Path $fixtureRoot 'SRDesktopFixture.exe'
    $fixture=Start-Process -FilePath $target -WorkingDirectory $fixtureRoot -PassThru
    $null=WaitFor {$fixture.Refresh(); !$fixture.HasExited -and $fixture.MainWindowHandle -ne 0} 14
    $old=Start-Process -FilePath (Join-Path $portable 'SessionRecovery.exe') -WorkingDirectory $portable -PassThru
    $null=WaitFor {ByName $old 'Dashboard'} 15 90
    Write-Output 'W08 Dashboard 1'
    $null=WaitFor {LegacyCaptureButton $old} 16
    Import-Module (Join-Path $portable 'SessionRecovery.psm1') -Force -ErrorAction Stop
    $snapshotDir=Join-Path $legacy 'snapshots'
    $expected=@()
    for($i=1;$i -le 3;$i++){
        $before=@(Get-ChildItem -LiteralPath $snapshotDir -File -Filter 'session-*.json*' -ErrorAction SilentlyContinue | ForEach-Object FullName)
        $button=WaitFor {LegacyCaptureButton $old} 17
        LegacyClick $old $button
        $null=WaitFor {
            $new=@(Get-ChildItem -LiteralPath $snapshotDir -File -Filter 'session-*.json*' -ErrorAction SilentlyContinue | Where-Object {$_.FullName -cnotin $before})
            $new.Count -eq 1 -and $null -ne (LegacyCaptureButton $old)
        } 19 45
        $found=@(Get-ChildItem -LiteralPath $snapshotDir -File -Filter 'session-*.json*' | Where-Object {$_.FullName -cnotin $before})
        Check ($found.Count -eq 1) 20
        $snap=Read-SRSnapshotFile -Path $found[0].FullName
        Check (@($snap.apps | Where-Object {$_.PSObject.Properties['exe'] -and $_.exe -ieq $target}).Count -ge 1) 21
        $expected+=@{at=[DateTimeOffset]::Parse([string]$snap.capturedAt,[Globalization.CultureInfo]::InvariantCulture).ToString('o'); fixture=$target}
        Start-Sleep -Milliseconds 1300
    }
    Check (@(Get-ChildItem -LiteralPath $snapshotDir -File -Filter 'session-*.json*').Count -eq 3) 22
    Check ((@($expected|ForEach-Object at|Select-Object -Unique)).Count -eq 3) 22
    [IO.File]::WriteAllText((Join-Path $PSScriptRoot 'results\expected.json'),($expected|ConvertTo-Json -Depth 3),(New-Object Text.UTF8Encoding($false)))
    Write-Output 'W08 ManualCaptures 3'
    Write-Output 'W08 OwnedTargets 3'
    Check (CloseOwned $old) 23
    $old=$null
    Check (CloseOwned $fixture) 24
    $original=$fixture.Id; $fixture=$null
    $oldBefore=Inventory $legacy
    Start-Sleep -Seconds 2
    Check ((Inventory $legacy) -ceq $oldBefore) 25
    Check (!$([string]::IsNullOrWhiteSpace($env:SR_NATIVE_ROOT)) -and $env:SR_NATIVE_ROOT.StartsWith($env:TEMP+'\',[StringComparison]::OrdinalIgnoreCase)) 29
    $desktop=Join-Path $env:SR_NATIVE_ROOT 'SessionRecovery.DesktopTest.exe'
    $native=Start-Process -FilePath $desktop -WorkingDirectory (Split-Path -Parent $desktop) -PassThru
    $null=WaitFor { $title=ById $native 'DesktopPageTitle'; $title -and $title.Current.Name -ceq 'Dashboard'} 30 90
    $records=Join-Path $profile 'Local Captures'
    Check (@(Get-ChildItem -LiteralPath $records -Filter 'capture-*.srse' -File -ErrorAction SilentlyContinue).Count -eq 0) 31
    function ImportThroughDiagnostics([int]$count){
        Click $native 'DesktopInsights' 32
        $null=WaitFor { $p=ById $native 'StudioPageTitle'; $p -and $p.Current.Name -ceq 'Diagnostics' } 33
        Click $native 'DesktopImportLegacy' 34
        $confirm=WaitFor {ByName $native 'Import' $true} 35
        $null=WaitFor {ByName $native 'Import Session Recovery 4.x snapshots?'} 36
        InvokeControl $confirm $native.Id 37
        $null=WaitFor {
            $status=ById $native 'LocalCaptureStatus'
            $status -and $status.Current.Name.Contains("$count imported") -and
                $status.Current.Name.Contains("$((3-$count)) already present")
        } 38 90
        Check (@(Get-ChildItem -LiteralPath $records -Filter 'capture-*.srse' -File).Count -eq 3) 39
    }
    ImportThroughDiagnostics 3
    Click $native 'DesktopNavSnapshots' 40
    $list=WaitFor {ById $native 'LocalCaptureHistory'} 41
    $null=WaitFor { @(All $list | Where-Object {$_.Current.Name.Contains('Imported')}).Count -ge 1 } 42
    Write-Output 'W08 DiagnosticsImported 3'
    Check ((Inventory $legacy) -ceq $oldBefore) 43
    Write-Output 'W08 LegacyManifestFirst 1'
    $nativeBefore=Inventory $records
    ImportThroughDiagnostics 0
    Check ((Inventory $records) -ceq $nativeBefore) 44
    Write-Output 'W08 RepeatNoNewIds 1'
    Check ((Inventory $legacy) -ceq $oldBefore) 45
    Write-Output 'W08 LegacyManifestRepeat 1'
    & (Join-Path $PSScriptRoot 'probe\SessionRecovery.LegacyProbe.exe')
    Check ($LASTEXITCODE -eq 0) 46
    Check ((Inventory $legacy) -ceq $oldBefore) 47
    $list=WaitFor {ById $native 'LocalCaptureHistory'} 48
    SelectRow $native $list 'Imported' 49
    Click $native 'LocalCaptureOpenRestore' 50
    $choices=WaitFor {ById $native 'LocalRestoreChoices' $true} 51
    $initial=ById $native 'LocalRestoreOpen' $true
    Check (!$initial -or !$initial.Current.IsEnabled) 52
    SelectRow $native $choices 'SRDesktopFixture.exe' 53
    Click $native 'LocalRestoreNext' 54 $true
    $exact=WaitFor {ById $native 'LocalRestoreExactItems' $true} 55
    $null=WaitFor { @(All $exact | Where-Object {$_.Current.Name -ieq $target}).Count -eq 1 } 56
    $consent=WaitFor {ById $native 'LocalRestoreConsentCheck' $true} 57
    $pattern=$null
    Check ($consent.TryGetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern,[ref]$pattern)) 58
    Check ($pattern.Current.ToggleState -eq [System.Windows.Automation.ToggleState]::Off) 59
    $go=ById $native 'LocalRestoreOpen' $true
    Check ($go -and !$go.Current.IsEnabled) 60
    Check (@(Get-Process -Name SRDesktopFixture -ErrorAction SilentlyContinue).Count -eq 0) 61
    $pattern.Toggle()
    Write-Output 'W08 ExactConsent 1'
    Click $native 'LocalRestoreOpen' 62 $true
    $null=WaitFor { $status=ById $native 'LocalRestoreStatus' $true; $status -and $status.Current.Name.Contains('Windows acknowledged 1 requests') -and $status.Current.Name.Contains('App windows observed: 1/1')} 63 60
    $reopened=WaitFor {
        $p=@(Get-Process -Name SRDesktopFixture -ErrorAction SilentlyContinue)
        if($p.Count -eq 1 -and $p[0].Id -ne $original -and $p[0].Path -ieq $target -and $p[0].MainWindowHandle -ne 0 -and $p[0].MainWindowTitle -ceq 'Disposable lab window'){$p[0]}
    } 64 60
    Write-Output 'W08 RestoredOwnedWindow 1'
    Check ((Inventory $legacy) -ceq $oldBefore) 65
    Write-Output 'W08 LegacyManifestRestore 1'
    Check (CloseOwned $reopened) 66; $reopened=$null
    Click $native 'LocalRestoreBack' 67 $true
    $null=WaitFor {
        $native.Refresh()
        $title=ById $native 'DesktopPageTitle'
        $title -and !$title.Current.IsOffscreen -and $null -eq (ById $native 'LocalRestoreChoices' $true)
    } 67
    # Actual restore is already proved. Disarm background protection in this
    # disposable native profile before the cleanup-only normal close.
    Click $native 'DesktopProtection' 68
    foreach($id in @('ProtectionActive','CloseToTray','ProtectAfterExit')){
        $option=WaitFor {ById $native $id} 69
        $toggle=$null
        Check ($option.TryGetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern,[ref]$toggle)) 69
        if($toggle.Current.ToggleState -eq [System.Windows.Automation.ToggleState]::On){$toggle.Toggle()}
    }
    Click $native 'PrimaryButton' 72
    $null=WaitFor { $status=ById $native 'LocalCaptureStatus'; $status -and $status.Current.Name.Contains('Protection settings saved') } 73
    $native.Refresh()
    Check (CloseOwned $native) 74; $native=$null
    Check ((Inventory $legacy) -ceq $oldBefore) 75
    Write-Output 'W08 NormalCleanup 1'
} catch {
    if($_.Exception.Message -cmatch '^W08 Failure [0-9]+$'){Write-Output $_.Exception.Message}
    else {Write-Output ('W08 Unexpected '+$_.Exception.GetType().Name+' '+$_.InvocationInfo.ScriptLineNumber)}
    exit 1
} finally {
    foreach($p in @($old,$native,$fixture,$reopened)){if($p){[void](CloseOwned $p)}}
}
