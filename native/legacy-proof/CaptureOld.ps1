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
    $nativeRoot=$env:SR_NATIVE_ROOT
    Check ($portable.StartsWith($env:TEMP+'\',[StringComparison]::OrdinalIgnoreCase) -and $nativeRoot.StartsWith($env:TEMP+'\',[StringComparison]::OrdinalIgnoreCase)) 13
    $fixtureRoot=Join-Path $env:TEMP 'owned restore fixture'
    Check (!(Test-Path -LiteralPath $fixtureRoot)) 13
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'smoke') -Destination $fixtureRoot -Recurse
    $target=Join-Path $fixtureRoot 'SRDesktopFixture.exe'
    $fixture=Start-Process -FilePath $target -WorkingDirectory $fixtureRoot -PassThru
    $null=WaitFor {$fixture.Refresh(); !$fixture.HasExited -and $fixture.MainWindowHandle -ne 0} 14
    $snapshots=Join-Path $legacy 'snapshots'
    $records=Join-Path $profile 'Local Captures'
    function Files([string]$dir,[string]$filter){
        @(Get-ChildItem -LiteralPath $dir -File -Filter $filter -ErrorAction SilentlyContinue | ForEach-Object FullName)
    }
    function Marker([string]$metric,[int]$i,$clock){
        Write-Output ('W08 {0} {1} {2}' -f $metric,$i,$clock.ElapsedMilliseconds)
    }
    for($i=1;$i -le 4;$i++){
        # Alternate first app so warm host drift is not always in one direction.
        $order=if($i % 2){@('old','native')}else{@('native','old')}
        foreach($kind in $order){
            if($kind -ceq 'old'){
                $before=@(Files $snapshots 'session-*.json*')
                Check ($before.Count -eq ($i-1)) 101
                $clock=[Diagnostics.Stopwatch]::StartNew()
                $old=Start-Process -FilePath (Join-Path $portable 'SessionRecovery.exe') -WorkingDirectory $portable -PassThru
                $button=WaitFor {if((ByName $old 'Dashboard')){LegacyCaptureButton $old}} 102 90
                $clock.Stop(); Marker 'OldLaunch' $i $clock
                # Allow the actual launcher to finish taking foreground; no
                # input is issued unless native PID/root/hit ownership holds.
                if($i -eq 1){Import-Module (Join-Path $portable 'SessionRecovery.psm1') -Force -ErrorAction Stop}
                $null=WaitFor {$old.Refresh(); if(!$old.HasExited -and $old.MainWindowHandle){[W08Mouse]::Activate($old.MainWindowHandle,$old.Id)}} 103 20
                $button=WaitFor {LegacyCaptureButton $old} 103
                $clock=[Diagnostics.Stopwatch]::StartNew()
                Check ([W08Mouse]::ClickButton($old.MainWindowHandle,$old.Id,$button)) 104
                $null=WaitFor {
                    $new=@(Files $snapshots 'session-*.json*' | Where-Object {$_ -cnotin $before})
                    $new.Count -eq 1 -and $null -ne (LegacyCaptureButton $old)
                } 105 90
                $clock.Stop(); Marker 'OldCapture' $i $clock
                $found=@(Files $snapshots 'session-*.json*' | Where-Object {$_ -cnotin $before})
                Check ($found.Count -eq 1) 106
                $snap=Read-SRSnapshotFile -Path $found[0]
                Check (@($snap.apps | Where-Object {$_.PSObject.Properties['exe'] -and $_.exe -ieq $target}).Count -ge 1) 107
                Check (CloseOwned $old) 108
                $old=$null
            } else {
                $before=@(Files $records 'capture-*.srse')
                Check ($before.Count -eq ($i-1)) 111
                $clock=[Diagnostics.Stopwatch]::StartNew()
                $native=Start-Process -FilePath (Join-Path $nativeRoot 'SessionRecovery.DesktopTest.exe') -WorkingDirectory $nativeRoot -PassThru
                try {
                    $start=WaitFor {
                        $title=ById $native 'DesktopPageTitle'
                        $b=ById $native 'LocalCaptureStart'
                        $stats=ById $native 'DesktopStats'
                        $count=$i-1
                        $readyStats=$stats -and $(if($count -eq 0){$stats.Current.Name.Contains('No snapshots yet')}else{$stats.Current.Name.StartsWith("$count snapshots")})
                        if($title -and $title.Current.Name -ceq 'Dashboard' -and $b -and $b.Current.IsEnabled -and !$b.Current.IsOffscreen -and $readyStats){$b}
                    } 112 90
                } catch {
                    $native.Refresh()
                    if($native.HasExited){Write-Output ("W08 NativeExited {0} {1}" -f $i,$native.ExitCode)}
                    else {
                        $title=ById $native 'DesktopPageTitle';$button=ById $native 'LocalCaptureStart';$stats=ById $native 'DesktopStats'
                        Write-Output ("W08 NativeWindow {0} {1}" -f $i,[int]($native.MainWindowHandle -ne 0))
                        Write-Output ("W08 NativeDashboard {0} {1}" -f $i,[int]($title -and $title.Current.Name -ceq 'Dashboard'))
                        Write-Output ("W08 NativeStartReady {0} {1}" -f $i,[int]($button -and $button.Current.IsEnabled -and !$button.Current.IsOffscreen))
                        Write-Output ("W08 NativeStatsReady {0} {1}" -f $i,[int]($stats -and ![string]::IsNullOrWhiteSpace($stats.Current.Name)))
                    }
                    throw
                }
                $clock.Stop(); Marker 'NativeLaunch' $i $clock
                $total=[Diagnostics.Stopwatch]::StartNew()
                $clock=[Diagnostics.Stopwatch]::StartNew()
                InvokeControl $start $native.Id 113
                $choices=WaitFor {
                    $list=ById $native 'LocalCaptureChoices'
                    if($list -and !$list.Current.IsOffscreen -and @(All $list | Where-Object {$_.Current.Name -like '*SRDesktopFixture*'}).Count -gt 0){$list}
                } 114 90
                $clock.Stop(); Marker 'NativeDiscover' $i $clock
                SelectRow $native $choices 'SRDesktopFixture' 115
                $save=WaitFor { $b=ById $native 'LocalCaptureSave'; if($b -and $b.Current.IsEnabled -and !$b.Current.IsOffscreen){$b} } 116
                $clock=[Diagnostics.Stopwatch]::StartNew()
                InvokeControl $save $native.Id 117
                $null=WaitFor {
                    $new=@(Files $records 'capture-*.srse' | Where-Object {$_ -cnotin $before})
                    $status=ById $native 'LocalCaptureStatus'
                    $ready=ById $native 'LocalCaptureStart'
                    $new.Count -eq 1 -and $status -and $status.Current.Name.Contains('Capture saved') -and $ready -and $ready.Current.IsEnabled -and !$ready.Current.IsOffscreen
                } 118 90
                $clock.Stop();$total.Stop(); Marker 'NativeSave' $i $clock;Marker 'NativeTotal' $i $total
                Check (CloseOwned $native) 119
                $native=$null
            }
            Start-Sleep -Milliseconds 1300
        }
        Check (@(Files $snapshots 'session-*.json*').Count -eq $i -and @(Files $records 'capture-*.srse').Count -eq $i) 120
    }
    [IO.File]::WriteAllText((Join-Path $PSScriptRoot 'results\expected.json'),(@{fixture=$target}|ConvertTo-Json),(New-Object Text.UTF8Encoding($false)))
    & (Join-Path $PSScriptRoot 'probe\SessionRecovery.LegacyProbe.exe')
    Check ($LASTEXITCODE -eq 0) 121
    Check (CloseOwned $fixture) 122
    $fixture=$null
    Write-Output 'W08 PerformanceVerified 4'
} catch {
    if($_.Exception.Message -cmatch '^W08 Failure [0-9]+$'){Write-Output $_.Exception.Message}
    else {Write-Output ('W08 Unexpected '+$_.Exception.GetType().Name+' '+$_.InvocationInfo.ScriptLineNumber)}
    exit 1
} finally {
    foreach($p in @($old,$native,$fixture,$reopened)){if($p){[void](CloseOwned $p)}}
}
