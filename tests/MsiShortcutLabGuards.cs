// Shared pure confirmation/evidence rules; C# 5 compatible for Windows PowerShell Pester.
using System;
using System.IO;
using System.Runtime.InteropServices;
using FILETIME = System.Runtime.InteropServices.ComTypes.FILETIME;
using System.Text;
using Microsoft.Win32.SafeHandles;

public static class MsiShortcutLabConfirmation
{
    public sealed class Window
    {
        public long Handle;
        public int Pid, Id;
        public bool Visible, Enabled;
        public string Class="", Text="";
        public Window[] Children=new Window[0];
    }
    public sealed class Choice
    {
        public long Root, Button;
        public int ControlId;
    }
    public static Choice Select(Window[] windows,int pid,bool cancel)
    {
        var owned=Array.FindAll(windows,w=>w.Pid==pid && w.Visible);
        if(owned.Length==0) return null;
        if(owned.Length!=1) throw new InvalidOperationException("Ambiguous confirmation: multiple owned windows.");
        var root=owned[0];
        if(!root.Enabled || root.Handle==0 || root.Class!="#32770" || root.Text!="Windows Installer")
            throw new InvalidOperationException("Unexpected confirmation window.");
        var visible=Array.FindAll(root.Children,w=>w.Visible);
        var body=Array.FindAll(visible,w=>w.Pid==pid && w.Class=="Static" && w.Text=="Are you sure you want to uninstall this product?");
        var buttons=Array.FindAll(visible,w=>w.Class=="Button");
        var yes=Array.FindAll(buttons,w=>w.Pid==pid && w.Enabled && w.Handle!=0 && w.Id==6 && w.Text.Replace("&","")=="Yes");
        var no=Array.FindAll(buttons,w=>w.Pid==pid && w.Enabled && w.Handle!=0 && w.Id==7 && w.Text.Replace("&","")=="No");
        if(body.Length!=1 || buttons.Length!=2 || yes.Length!=1 || no.Length!=1 || yes[0].Handle==no[0].Handle)
            throw new InvalidOperationException("Unexpected confirmation body or buttons.");
        return new Choice { Root=root.Handle, Button=(cancel?no[0]:yes[0]).Handle, ControlId=cancel?7:6 };
    }

    // The same full predicate is used both for initial selection and immediately
    // before invocation, never just the button caption or cached root handle.
    public static Choice Revalidate(Window[] windows,int pid,Choice expected)
    {
        if(expected==null || (expected.ControlId!=6 && expected.ControlId!=7))
            throw new InvalidOperationException("Confirmation changed before invocation.");
        var actual=Select(windows,pid,expected.ControlId==7);
        if(actual==null || actual.Root!=expected.Root || actual.Button!=expected.Button || actual.ControlId!=expected.ControlId)
            throw new InvalidOperationException("Confirmation changed before invocation.");
        return actual;
    }
}

public static class MsiShortcutLabEvidence
{
    private const uint Directory=0x10, Device=0x40, Reparse=0x400, Disk=1;
    public static void ValidateFile(uint attributes,uint fileType,uint links,long size,int cap)
    {
        if((attributes & (Directory|Device|Reparse))!=0 || fileType!=Disk || links!=1 || size<=0 || size>cap || cap<=0 || cap>512)
            throw new InvalidOperationException("Invalid evidence file.");
    }
    public static void ValidateDirectory(uint attributes,uint fileType)
    {
        if((attributes & Directory)==0 || (attributes & (Device|Reparse))!=0 || fileType!=Disk)
            throw new InvalidOperationException("Invalid evidence directory.");
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct FileInformation
    {
        public uint Attributes;
        public FILETIME Created,Accessed,Written;
        public uint Volume,SizeHigh,SizeLow,Links,IndexHigh,IndexLow;
    }
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    private static extern SafeFileHandle CreateFileW(string path,uint access,uint share,IntPtr security,uint creation,uint flags,IntPtr template);
    [DllImport("kernel32.dll",SetLastError=true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file,out FileInformation info);
    [DllImport("kernel32.dll")] private static extern uint GetFileType(SafeFileHandle file);
    private static FileInformation Info(SafeFileHandle handle)
    {
        FileInformation info;
        if(handle.IsInvalid || !GetFileInformationByHandle(handle,out info))
            throw new InvalidOperationException("Invalid evidence handle.");
        return info;
    }

    // The supervisor controls the fixture root ACL. The child controls only its
    // results directory. Open that directory without following a reparse point
    // and hold it without delete sharing while opening the fixed leaf likewise.
    // Never open a path supplied by the child; never follow a hard link.
    public static string Read(string trustedResults,string leaf,bool optional)
    {
        int cap=leaf=="stages.txt"?512:leaf=="confirm-ready.txt"?32:0;
        if(cap==0) throw new InvalidOperationException("Unexpected evidence name.");
        using(var directory=CreateFileW(trustedResults,0x80,1,IntPtr.Zero,3,0x02200000,IntPtr.Zero))
        {
            var folder=Info(directory);
            ValidateDirectory(folder.Attributes,GetFileType(directory));
            using(var file=CreateFileW(Path.Combine(trustedResults,leaf),0x80000000,1,IntPtr.Zero,3,0x00200000,IntPtr.Zero))
            {
                int error=Marshal.GetLastWin32Error();
                if(file.IsInvalid && optional && error==2) return null;
                var info=Info(file);
                long size=checked((long)(((ulong)info.SizeHigh<<32)|info.SizeLow));
                ValidateFile(info.Attributes,GetFileType(file),info.Links,size,cap);
                if(info.Volume!=folder.Volume) throw new InvalidOperationException("Invalid evidence volume.");
                using(var stream=new FileStream(file,FileAccess.Read))
                {
                    byte[] bytes=new byte[(int)size];
                    int offset=0;
                    while(offset<bytes.Length)
                    {
                        int count=stream.Read(bytes,offset,bytes.Length-offset);
                        if(count==0) throw new InvalidOperationException("Incomplete evidence file.");
                        offset+=count;
                    }
                    if(stream.ReadByte()!=-1) throw new InvalidOperationException("Oversized evidence file.");
                    return new UTF8Encoding(false,true).GetString(bytes);
                }
            }
        }
    }
}
