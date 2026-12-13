using System.Runtime.InteropServices;

namespace CoreSweep.Core.Cleaning;

// IFileOperation supports an explicit recycle request on Windows 8+.
// Never retry a failed shell operation with permanent deletion.
internal static class RecycleBin
{
    private const uint RecycleOnDelete = 0x00080000, EarlyFailure = 0x00100000;
    private const uint Silent = 4, NoConfirmation = 16, NoErrorUi = 1024;

    internal static (bool Ok, string Error) Move(string path)
    {
        (bool, string) result = (false, "Shell operation failed");
        var thread = new Thread(() =>
        {
            IFileOperation? op = null;
            object? item = null;
            try
            {
                op = (IFileOperation)new FileOperation();
                var iid = new Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE");
                SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out item);
                op.SetOperationFlags(RecycleOnDelete | EarlyFailure | Silent | NoErrorUi | NoConfirmation);
                IntPtr shellItem = Marshal.GetIUnknownForObject(item);
                try
                {
                    Marshal.ThrowExceptionForHR(Marshal.QueryInterface(shellItem, in iid, out var typed));
                    try { op.DeleteItem(typed, IntPtr.Zero); }
                    finally { Marshal.Release(typed); }
                }
                finally { Marshal.Release(shellItem); }
                op.PerformOperations();
                op.GetAnyOperationsAborted(out bool aborted);
                if (!aborted && !Path.Exists(path)) result = (true, "");
            }
            catch (Exception ex) { result = (false, ex.Message); }
            finally
            {
                if (item != null) Marshal.ReleaseComObject(item);
                if (op != null) Marshal.ReleaseComObject(op);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return result;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false, ExactSpelling = true)]
    private static extern void SHCreateItemFromParsingName(string name, IntPtr context, ref Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out object item);

    [ComImport, Guid("3AD05575-8857-4850-9277-11B85BDB8E09")]
    private class FileOperation;

    [ComImport, Guid("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperation
    {
        void Advise();
        void Unadvise();
        void SetOperationFlags(uint flags);
        void SetProgressMessage();
        void SetProgressDialog();
        void SetProperties();
        void SetOwnerWindow();
        void ApplyPropertiesToItem();
        void ApplyPropertiesToItems();
        void RenameItem();
        void RenameItems();
        void MoveItem();
        void MoveItems();
        void CopyItem();
        void CopyItems();
        void DeleteItem(IntPtr item, IntPtr sink);
        void DeleteItems();
        void NewItem();
        void PerformOperations();
        void GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
    }
}
