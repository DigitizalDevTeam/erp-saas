using System.ComponentModel;
using System.Runtime.InteropServices;

namespace ErpPos.Desktop.Printing;

/// <summary>
/// Sends raw bytes to a Windows printer (RAW data type, through the spooler): ESC/POS commands that a
/// rendered page can't carry, such as the cash drawer pulse.
/// </summary>
internal static class RawPrinter
{
    /// <summary>ESC p 0 25 250: pulse drawer pin 2 (the usual drawer port of a receipt printer).</summary>
    public static readonly byte[] DrawerPulse = [0x1B, 0x70, 0x00, 0x19, 0xFA];

    /// <summary>Returns null on success, else the Windows error text.</summary>
    public static string? Send(string printerName, byte[] data, string jobName)
    {
        if (!NativeMethods.OpenPrinter(printerName, out var handle, IntPtr.Zero))
        {
            return new Win32Exception(Marshal.GetLastWin32Error()).Message;
        }

        try
        {
            var doc = new NativeMethods.DocInfo { DocName = jobName, DataType = "RAW" };
            if (NativeMethods.StartDocPrinter(handle, 1, doc) == 0)
            {
                return new Win32Exception(Marshal.GetLastWin32Error()).Message;
            }

            try
            {
                if (!NativeMethods.StartPagePrinter(handle))
                {
                    return new Win32Exception(Marshal.GetLastWin32Error()).Message;
                }

                var buffer = Marshal.AllocCoTaskMem(data.Length);
                try
                {
                    Marshal.Copy(data, 0, buffer, data.Length);
                    if (!NativeMethods.WritePrinter(handle, buffer, data.Length, out _))
                    {
                        return new Win32Exception(Marshal.GetLastWin32Error()).Message;
                    }
                }
                finally
                {
                    Marshal.FreeCoTaskMem(buffer);
                    NativeMethods.EndPagePrinter(handle);
                }
            }
            finally
            {
                NativeMethods.EndDocPrinter(handle);
            }

            return null;
        }
        finally
        {
            NativeMethods.ClosePrinter(handle);
        }
    }

#pragma warning disable SYSLIB1054, CA1838 // classic spooler API with a struct of strings; called rarely (drawer button)
    private static class NativeMethods
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public sealed class DocInfo
        {
            public string? DocName;
            public string? OutputFile;
            public string? DataType;
        }

        [DllImport("winspool.drv", EntryPoint = "OpenPrinterW", SetLastError = true, CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool OpenPrinter(string printerName, out IntPtr handle, IntPtr defaults);

        [DllImport("winspool.drv", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool ClosePrinter(IntPtr handle);

        [DllImport("winspool.drv", EntryPoint = "StartDocPrinterW", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern int StartDocPrinter(IntPtr handle, int level, [In] DocInfo docInfo);

        [DllImport("winspool.drv", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool EndDocPrinter(IntPtr handle);

        [DllImport("winspool.drv", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool StartPagePrinter(IntPtr handle);

        [DllImport("winspool.drv", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool EndPagePrinter(IntPtr handle);

        [DllImport("winspool.drv", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool WritePrinter(IntPtr handle, IntPtr bytes, int count, out int written);
    }
#pragma warning restore SYSLIB1054, CA1838
}
