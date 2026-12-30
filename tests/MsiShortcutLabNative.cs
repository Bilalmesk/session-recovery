// Test-only Windows adapter. No window-station changes, elevation or broad input.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Window = MsiShortcutLabConfirmation.Window;

public static class MsiShortcutLabNative
{
    private delegate bool Walk(IntPtr window, IntPtr unused);
    [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)]
    private struct ShellInfo
    {
        public int Size;
        public uint Mask;
        public IntPtr Hwnd;
        public string Verb, File, Parameters, Directory;
        public int Show;
        public IntPtr Instance, IdList;
        public string ClassName;
        public IntPtr ClassKey;
        public uint HotKey;
        public IntPtr Icon, Process;
    }
    [DllImport("shell32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    private static extern bool ShellExecuteExW(ref ShellInfo info);
    [DllImport("shell32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    private static extern IntPtr CommandLineToArgvW(string commandLine, out int count);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr memory);
    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", SetLastError=true)] private static extern uint GetProcessId(IntPtr process);
    [DllImport("kernel32.dll", SetLastError=true)] private static extern bool ProcessIdToSessionId(uint pid,out uint session);
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    private static extern bool QueryFullProcessImageNameW(IntPtr process,uint flags,StringBuilder image,ref uint size);
    [DllImport("kernel32.dll", SetLastError=true)] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", SetLastError=true)] private static extern uint WaitForSingleObject(IntPtr process,uint timeout);
    [DllImport("kernel32.dll", SetLastError=true)] private static extern bool GetExitCodeProcess(IntPtr process,out uint code);
    [DllImport("advapi32.dll", SetLastError=true)] private static extern bool OpenProcessToken(IntPtr process,uint access,out IntPtr token);
    [DllImport("advapi32.dll", SetLastError=true)]
    private static extern bool GetTokenInformation(IntPtr token,int kind,IntPtr value,int length,out int needed);
    [DllImport("advapi32.dll")] private static extern IntPtr GetSidSubAuthorityCount(IntPtr sid);
    [DllImport("advapi32.dll")] private static extern IntPtr GetSidSubAuthority(IntPtr sid,uint index);
    [DllImport("advapi32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    private static extern bool ConvertSidToStringSidW(IntPtr sid,out IntPtr text);

    [DllImport("user32.dll")] private static extern IntPtr GetProcessWindowStation();
    [DllImport("user32.dll")] private static extern IntPtr GetThreadDesktop(uint threadId);
    [DllImport("user32.dll", SetLastError=true)] private static extern IntPtr OpenInputDesktop(uint flags,bool inherit,uint access);
    [DllImport("user32.dll")] private static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("user32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    private static extern bool GetUserObjectInformationW(IntPtr handle,int index,StringBuilder text,uint size,out uint needed);
    [DllImport("user32.dll")] private static extern bool EnumWindows(Walk visit,IntPtr unused);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr root,Walk visit,IntPtr unused);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window,out uint pid);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsChild(IntPtr root,IntPtr child);
    [DllImport("user32.dll")] private static extern int GetDlgCtrlID(IntPtr child);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]
    private static extern int GetClassNameW(IntPtr window,StringBuilder value,int count);
    [DllImport("user32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    private static extern IntPtr SendMessageTimeoutW(IntPtr window,uint message,UIntPtr wparam,StringBuilder lparam,uint flags,uint wait,out UIntPtr result);
    [DllImport("user32.dll", EntryPoint="SendMessageTimeoutW", SetLastError=true)]
    private static extern IntPtr SendButton(IntPtr window,uint message,UIntPtr wparam,IntPtr lparam,uint flags,uint wait,out UIntPtr result);
    [DllImport("msi.dll",CharSet=CharSet.Unicode)] private static extern int MsiQueryProductStateW(string productCode);

    public sealed class Client
    {
        public int Pid, Session;
        public string Sid="", Image="";
        public bool Medium;
    }
    private static void Require(bool value,string reason)
    {
        if(!value) throw new InvalidOperationException(reason);
    }
    private static string ObjectName(IntPtr handle)
    {
        var text=new StringBuilder(256);
        Require(handle!=IntPtr.Zero && GetUserObjectInformationW(handle,2,text,512,out _),"Cannot identify desktop object.");
        return text.ToString();
    }
    public static void RequireNormalDesktop()
    {
        Require(Environment.UserInteractive && Thread.CurrentThread.GetApartmentState()==ApartmentState.STA &&
            ObjectName(GetProcessWindowStation())=="WinSta0" &&
            ObjectName(GetThreadDesktop(GetCurrentThreadId()))=="Default","No normal interactive STA desktop.");
        IntPtr input=OpenInputDesktop(0,false,1);
        Require(input!=IntPtr.Zero,"Cannot read input desktop.");
        try { Require(ObjectName(input)=="Default","Input desktop is not the normal desktop."); }
        finally { CloseDesktop(input); }
    }
    private static IntPtr TokenInfo(IntPtr token,int kind)
    {
        GetTokenInformation(token,kind,IntPtr.Zero,0,out int needed);
        Require(needed>0 && needed<65536,"Unexpected token information size.");
        IntPtr buffer=Marshal.AllocHGlobal(needed);
        if(GetTokenInformation(token,kind,buffer,needed,out _)) return buffer;
        Marshal.FreeHGlobal(buffer);
        throw new InvalidOperationException("Cannot inspect process token.");
    }
    public static Client Describe(IntPtr process)
    {
        uint pid=GetProcessId(process);
        uint session=0;
        Require(pid!=0 && ProcessIdToSessionId(pid,out session),"Cannot identify process session.");
        var image=new StringBuilder(32768);
        uint size=(uint)image.Capacity;
        Require(QueryFullProcessImageNameW(process,0,image,ref size),"Cannot identify process image.");
        Require(OpenProcessToken(process,8,out IntPtr token),"Cannot inspect process token.");
        IntPtr user=IntPtr.Zero,level=IntPtr.Zero,elevated=IntPtr.Zero,sidText=IntPtr.Zero;
        try
        {
            user=TokenInfo(token,1);
            level=TokenInfo(token,25);
            elevated=TokenInfo(token,20);
            IntPtr sid=Marshal.ReadIntPtr(level);
            byte count=Marshal.ReadByte(GetSidSubAuthorityCount(sid));
            Require(count>0,"Missing token integrity level.");
            int rid=Marshal.ReadInt32(GetSidSubAuthority(sid,(uint)(count-1)));
            Require(ConvertSidToStringSidW(Marshal.ReadIntPtr(user),out sidText),"Cannot identify token user.");
            return new Client { Pid=(int)pid, Session=(int)session, Image=image.ToString(),
                Sid=Marshal.PtrToStringUni(sidText), Medium=rid>=0x2000 && rid<0x3000 && Marshal.ReadInt32(elevated)==0 };
        }
        finally
        {
            if(sidText!=IntPtr.Zero) LocalFree(sidText);
            foreach(var p in new[]{user,level,elevated}) if(p!=IntPtr.Zero) Marshal.FreeHGlobal(p);
            CloseHandle(token);
        }
    }
    public static Client Self() => Describe(GetCurrentProcess());
    public static IntPtr StartLink(string link)
    {
        RequireNormalDesktop();
        Require(string.Equals(System.IO.Path.GetExtension(link),".lnk",StringComparison.OrdinalIgnoreCase),"Expected installed shortcut.");
        // Execute the actual shortcut; never override its arguments or working directory.
        var info=new ShellInfo { Size=Marshal.SizeOf<ShellInfo>(),Mask=0x40|0x100,File=link,Show=1 };
        Require(ShellExecuteExW(ref info),"Shell could not open the installed shortcut.");
        Require(info.Process!=IntPtr.Zero,"Shell returned no observable client process.");
        return info.Process;
    }
    public static string[] ParseCommandLine(string commandLine)
    {
        Require(!string.IsNullOrWhiteSpace(commandLine),"Cannot read client command line.");
        IntPtr args=CommandLineToArgvW(commandLine,out int count);
        Require(args!=IntPtr.Zero,"Cannot parse client command line.");
        try
        {
            var result=new string[count];
            for(int i=0;i<count;i++) result[i]=Marshal.PtrToStringUni(Marshal.ReadIntPtr(args,i*IntPtr.Size));
            return result;
        }
        finally { LocalFree(args); }
    }
    public static bool Running(IntPtr handle)
    {
        uint status=WaitForSingleObject(handle,0);
        Require(status==0 || status==258,"Cannot observe client process.");
        return status==258;
    }
    public static int WaitExit(IntPtr handle,uint timeout)
    {
        Require(WaitForSingleObject(handle,timeout)==0,"Uninstall client did not exit in time.");
        Require(GetExitCodeProcess(handle,out uint code),"Uninstall client did not return an exit code.");
        return checked((int)code);
    }
    public static void Close(IntPtr handle) { if(handle!=IntPtr.Zero) CloseHandle(handle); }
    public static int ProductState(string productCode) => MsiQueryProductStateW(productCode);
    private static int WindowPid(IntPtr handle)
    {
        return GetWindowThreadProcessId(handle,out uint pid)==0 ? 0:(int)pid;
    }
    private static string Caption(IntPtr handle)
    {
        var value=new StringBuilder(1024);
        Require(SendMessageTimeoutW(handle,0x000D,(UIntPtr)value.Capacity,value,3,1000,out _)!=IntPtr.Zero,"Owned window text unavailable.");
        return value.ToString();
    }
    private static string ClassOf(IntPtr handle)
    {
        var value=new StringBuilder(256);
        Require(GetClassNameW(handle,value,value.Capacity)>0,"Owned window class unavailable.");
        return value.ToString();
    }
    private static Window ReadWindow(IntPtr handle,int pid,bool children)
    {
        Require(WindowPid(handle)==pid,"Owned window identity changed.");
        var result=new Window{Handle=handle.ToInt64(),Pid=pid,Id=GetDlgCtrlID(handle),Class=ClassOf(handle),
            Text=Caption(handle),Visible=IsWindowVisible(handle),Enabled=IsWindowEnabled(handle)};
        if(children)
        {
            var descendants=new List<IntPtr>();
            EnumChildWindows(handle,(child,unused)=>{if(WindowPid(child)==pid && IsWindowVisible(child)) descendants.Add(child); return true;},IntPtr.Zero);
            var rows=new List<Window>();
            foreach(var child in descendants) rows.Add(ReadWindow(child,pid,false));
            result.Children=rows.ToArray();
        }
        return result;
    }
    public static Window[] Dialogs(IntPtr process,int pid)
    {
        RequireNormalDesktop();
        Require(Running(process) && GetProcessId(process)==pid,"Client changed before UI observation.");
        var roots=new List<IntPtr>();
        EnumWindows((window,unused)=>{if(WindowPid(window)==pid && IsWindowVisible(window)) roots.Add(window); return true;},IntPtr.Zero);
        var rows=new List<Window>();
        foreach(var root in roots) rows.Add(ReadWindow(root,pid,true));
        return rows.ToArray();
    }
    public static void Click(IntPtr process,Client expectedClient,MsiShortcutLabConfirmation.Choice expected,Action verifyClient)
    {
        RequireNormalDesktop();
        Require(expectedClient!=null && expectedClient.Medium && verifyClient!=null,"Missing confirmation client identity.");
        // Re-read the exact command line and its product code on the held handle.
        verifyClient();
        var actual=Describe(process);
        int pid=expectedClient.Pid;
        Require(actual.Pid==pid && actual.Session==expectedClient.Session && actual.Sid==expectedClient.Sid &&
            actual.Image.Equals(expectedClient.Image,StringComparison.OrdinalIgnoreCase) && actual.Medium,
            "Uninstall client identity changed before invocation.");
        // This is the same whole-dialog predicate used for the original choice,
        // including unique root, exact body and both expected visible buttons.
        var choice=MsiShortcutLabConfirmation.Revalidate(Dialogs(process,pid),pid,expected);
        IntPtr root=new IntPtr(choice.Root),button=new IntPtr(choice.Button);
        int id=choice.ControlId;
        RequireNormalDesktop();
        Require(Running(process) && GetProcessId(process)==pid &&
            WindowPid(root)==pid && WindowPid(button)==pid && IsChild(root,button) &&
            IsWindowVisible(root) && IsWindowVisible(button) && IsWindowEnabled(root) && IsWindowEnabled(button) &&
            ClassOf(root)=="#32770" && Caption(root)=="Windows Installer" &&
            ClassOf(button)=="Button" && GetDlgCtrlID(button)==id &&
            (id==6 && Caption(button).Replace("&","")=="Yes" || id==7 && Caption(button).Replace("&","")=="No"),
            "Confirmation identity changed before invocation.");
        // Fail if any part of the complete dialog changed during identity checks.
        MsiShortcutLabConfirmation.Revalidate(Dialogs(process,pid),pid,expected);
        Require(WindowPid(root)==pid && WindowPid(button)==pid && IsChild(root,button) && Running(process),
            "Confirmation owner changed before invocation.");
        Require(SendButton(button,0x00F5,UIntPtr.Zero,IntPtr.Zero,3,2000,out _)!=IntPtr.Zero,"Exact confirmation could not be invoked.");
    }
}
