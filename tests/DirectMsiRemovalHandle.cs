// Test-only negative control. Never used by the ordinary installer smoke.
using System;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

public static class DirectMsiRemovalHandle
{
    [StructLayout(LayoutKind.Sequential)]
    private struct FileInformation
    {
        internal uint Attributes, CreationLow, CreationHigh, AccessLow, AccessHigh,
            WriteLow, WriteHigh, Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }
    [DllImport("kernel32.dll", EntryPoint="CreateFileW", CharSet=CharSet.Unicode,
        SetLastError=true, ExactSpelling=true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share,
        IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError=true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle,
        out FileInformation info);
    [DllImport("kernel32.dll", EntryPoint="GetFinalPathNameByHandleW", CharSet=CharSet.Unicode,
        SetLastError=true, ExactSpelling=true)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle handle,
        StringBuilder path, uint capacity, uint flags);
    [DllImport("msi.dll", EntryPoint="MsiQueryProductStateW", CharSet=CharSet.Unicode, ExactSpelling=true)]
    private static extern int MsiQueryProductState(string product);
    [DllImport("msi.dll", EntryPoint="MsiEnumRelatedProductsW", CharSet=CharSet.Unicode, ExactSpelling=true)]
    private static extern uint MsiEnumRelatedProducts(string upgrade, uint reserved,
        uint index, StringBuilder product);

    public static bool ProductAbsent(string product)
    {
        return MsiQueryProductState(product) == -1; // INSTALLSTATE_UNKNOWN
    }

    public static bool ProductInstalled(string product)
    {
        return MsiQueryProductState(product) == 5; // INSTALLSTATE_DEFAULT
    }

    public static bool NoRelatedProducts(string upgrade)
    {
        return MsiEnumRelatedProducts(upgrade, 0, 0, new StringBuilder(39)) == 259; // ERROR_NO_MORE_ITEMS
    }

    public static SafeFileHandle OpenDirectory(string path)
    {
        // FILE_LIST_DIRECTORY; FILE_SHARE_READ | FILE_SHARE_WRITE, intentionally
        // no FILE_SHARE_DELETE; OPEN_EXISTING; BACKUP_SEMANTICS | OPEN_REPARSE_POINT.
        SafeFileHandle handle = CreateFile(path, 1, 3, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
        try
        {
            FileInformation info;
            if (handle.IsInvalid || !GetFileInformationByHandle(handle, out info) ||
                (info.Attributes & 0x10) == 0 || (info.Attributes & 0x400) != 0)
                throw new InvalidOperationException("Unable to pin the ordinary owned directory.");
            var final = new StringBuilder(32768);
            uint count = GetFinalPathNameByHandle(handle, final, (uint)final.Capacity, 0);
            if (count == 0 || count >= (uint)final.Capacity ||
                !String.Equals(final.ToString(), @"\\?\" + path, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Owned directory identity did not match.");
            return handle;
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }
}
