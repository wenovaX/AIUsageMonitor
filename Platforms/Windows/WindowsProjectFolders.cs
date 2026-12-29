#if WINDOWS_PROJECTS
using System.Runtime.InteropServices;

namespace AIUsageMonitor;

// The WinUI folder picker accepts a single item. The Shell dialog supports
// multiple folders in one selection and pumps the owning window's STA.
internal static class WindowsProjectFolders
{
    private const uint PickFolders = 0x20, ForceFileSystem = 0x40, AllowMultiSelect = 0x200,
        PathMustExist = 0x800, DontAddToRecent = 0x02000000;
    private const int Cancelled = unchecked((int)0x800704C7);
    private const uint FileSystemPath = 0x80058000;

    internal static string[] Pick(Microsoft.UI.WindowId window, string title)
    {
        var owner = Microsoft.UI.Win32Interop.GetWindowFromWindowId(window);
        if (owner == 0) throw new InvalidOperationException();
        var type = Type.GetTypeFromCLSID(new Guid("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7"), true)!;
        var dialog = (IFileOpenDialog)Activator.CreateInstance(type)!;
        try
        {
            dialog.GetOptions(out var options);
            const uint required = PickFolders | ForceFileSystem | AllowMultiSelect | PathMustExist | DontAddToRecent;
            dialog.SetOptions(options | required);
            dialog.SetTitle(title);
#if DOCUMENTATION_PREVIEW
            dialog.GetOptions(out var active);
            if ((active & required) != required) throw new InvalidOperationException("Folder picker options missing.");
            return [];
#else
            int result = dialog.Show(owner);
            if (result == Cancelled) return [];
            Marshal.ThrowExceptionForHR(result);
            dialog.GetResults(out var items);
            try
            {
                items.GetCount(out uint count);
                var paths = new string[count];
                for (uint i = 0; i < count; i++)
                {
                    items.GetItemAt(i, out var item);
                    try { item.GetDisplayName(FileSystemPath, out paths[i]); }
                    finally { Marshal.ReleaseComObject(item); }
                }
                return paths;
            }
            finally { Marshal.ReleaseComObject(items); }
#endif
        }
        finally { Marshal.ReleaseComObject(dialog); }
    }

    // Preserve the inherited IFileDialog vtable slots through GetResults.
    [ComImport, Guid("D57C7288-D4AD-4768-BE02-9D969532D960"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOpenDialog
    {
        [PreserveSig] int Show(nint owner);
        void SetFileTypes(); void SetFileTypeIndex(); void GetFileTypeIndex();
        void Advise(); void Unadvise();
        void SetOptions(uint options);
        void GetOptions(out uint options);
        void SetDefaultFolder(); void SetFolder(); void GetFolder(); void GetCurrentSelection();
        void SetFileName(); void GetFileName();
        void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
        void SetOkButtonLabel(); void SetFileNameLabel(); void GetResult(); void AddPlace();
        void SetDefaultExtension(); void Close(); void SetClientGuid(); void ClearClientData(); void SetFilter();
        void GetResults(out IShellItemArray items);
    }

    [ComImport, Guid("B63EA76D-1F85-456F-A19C-48159EFA858B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemArray
    {
        void BindToHandler(); void GetPropertyStore(); void GetPropertyDescriptionList(); void GetAttributes();
        void GetCount(out uint count);
        void GetItemAt(uint index, out IShellItem item);
    }

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void BindToHandler(); void GetParent();
        void GetDisplayName(uint format, [MarshalAs(UnmanagedType.LPWStr)] out string path);
    }
}
#endif
