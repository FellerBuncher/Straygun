// Minimal HID output for the A10C UFC: Win32 SetupAPI + hid.dll, no extra libraries.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Straygun
{
    static class HidNative
    {
        public const int DIGCF_PRESENT = 0x2, DIGCF_DEVICEINTERFACE = 0x10;
        public const uint GENERIC_WRITE = 0x40000000, FILE_SHARE_RW = 3, OPEN_EXISTING = 3;

        [StructLayout(LayoutKind.Sequential)]
        public struct SP_DEVICE_INTERFACE_DATA { public int cbSize; public Guid InterfaceClassGuid; public int Flags; public IntPtr Reserved; }

        [StructLayout(LayoutKind.Sequential)]
        public struct HIDD_ATTRIBUTES { public int Size; public ushort VendorID; public ushort ProductID; public ushort VersionNumber; }

        [DllImport("hid.dll")] public static extern void HidD_GetHidGuid(out Guid g);
        [DllImport("hid.dll", SetLastError = true)] public static extern bool HidD_GetAttributes(SafeFileHandle h, ref HIDD_ATTRIBUTES a);
        [DllImport("hid.dll", SetLastError = true)] public static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr p);
        [DllImport("hid.dll")] public static extern bool HidD_FreePreparsedData(IntPtr p);
        [DllImport("hid.dll")] public static extern int HidP_GetCaps(IntPtr p, byte[] caps);   // HIDP_CAPS: 64 bytes
        [DllImport("hid.dll", SetLastError = true)] public static extern bool HidD_SetOutputReport(SafeFileHandle h, byte[] b, int len);
        [DllImport("hid.dll", CharSet = CharSet.Unicode)] public static extern bool HidD_GetManufacturerString(SafeFileHandle h, StringBuilder sb, int bytes);
        [DllImport("hid.dll", CharSet = CharSet.Unicode)] public static extern bool HidD_GetProductString(SafeFileHandle h, StringBuilder sb, int bytes);

        [DllImport("setupapi.dll", SetLastError = true)] public static extern IntPtr SetupDiGetClassDevs(ref Guid g, IntPtr enumerator, IntPtr hwnd, int flags);
        [DllImport("setupapi.dll", SetLastError = true)] public static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr devInfo, ref Guid g, int index, ref SP_DEVICE_INTERFACE_DATA d);
        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref SP_DEVICE_INTERFACE_DATA d, IntPtr detail, int size, out int required, IntPtr devInfo);
        [DllImport("setupapi.dll")] public static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr tmpl);
        [DllImport("kernel32.dll", SetLastError = true)] public static extern bool WriteFile(SafeFileHandle h, byte[] b, int n, out int written, IntPtr overlapped);
    }

    /// <summary>One open HID collection of the UFC that accepts output reports.</summary>
    sealed class HidDevice : IDisposable
    {
        readonly SafeFileHandle handle;
        readonly int outLen;
        public readonly string Name;

        HidDevice(SafeFileHandle h, int len, string name) { handle = h; outLen = len; Name = name; }

        static List<string> DevicePaths()
        {
            var paths = new List<string>();
            Guid g;
            HidNative.HidD_GetHidGuid(out g);
            IntPtr set = HidNative.SetupDiGetClassDevs(ref g, IntPtr.Zero, IntPtr.Zero, HidNative.DIGCF_PRESENT | HidNative.DIGCF_DEVICEINTERFACE);
            if (set == IntPtr.Zero || set == new IntPtr(-1)) return paths;
            try
            {
                var d = new HidNative.SP_DEVICE_INTERFACE_DATA();
                d.cbSize = Marshal.SizeOf(d);
                for (int i = 0; HidNative.SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref g, i, ref d); i++)
                {
                    int need;
                    HidNative.SetupDiGetDeviceInterfaceDetail(set, ref d, IntPtr.Zero, 0, out need, IntPtr.Zero);
                    if (need <= 0) continue;
                    IntPtr buf = Marshal.AllocHGlobal(need);
                    try
                    {
                        Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6);   // SP_DEVICE_INTERFACE_DETAIL_DATA_W.cbSize
                        if (HidNative.SetupDiGetDeviceInterfaceDetail(set, ref d, buf, need, out need, IntPtr.Zero))
                            paths.Add(Marshal.PtrToStringUni(new IntPtr(buf.ToInt64() + 4)));
                    }
                    finally { Marshal.FreeHGlobal(buf); }
                }
            }
            finally { HidNative.SetupDiDestroyDeviceInfoList(set); }
            return paths;
        }

        /// <summary>Finds and opens the UFC, or returns null.</summary>
        public static HidDevice Open(int vid, int pid)
        {
            foreach (string path in DevicePaths())
            {
                // query-only open first: reading the IDs needs no access rights
                using (var q = HidNative.CreateFile(path, 0, HidNative.FILE_SHARE_RW, IntPtr.Zero, HidNative.OPEN_EXISTING, 0, IntPtr.Zero))
                {
                    if (q.IsInvalid) continue;
                    var a = new HidNative.HIDD_ATTRIBUTES();
                    a.Size = Marshal.SizeOf(a);
                    if (!HidNative.HidD_GetAttributes(q, ref a) || a.VendorID != vid || a.ProductID != pid) continue;
                }
                var h = HidNative.CreateFile(path, HidNative.GENERIC_WRITE, HidNative.FILE_SHARE_RW, IntPtr.Zero, HidNative.OPEN_EXISTING, 0, IntPtr.Zero);
                if (h.IsInvalid) continue;
                int len = OutputLength(h);
                if (len <= 0) { h.Dispose(); continue; }   // a collection without output reports (e.g. the buttons)
                return new HidDevice(h, len, Describe(h));
            }
            return null;
        }

        static int OutputLength(SafeFileHandle h)
        {
            IntPtr pp;
            if (!HidNative.HidD_GetPreparsedData(h, out pp)) return 0;
            try
            {
                var caps = new byte[64];
                if (HidNative.HidP_GetCaps(pp, caps) != 0x00110000) return 0;   // HIDP_STATUS_SUCCESS
                return BitConverter.ToUInt16(caps, 6);                          // OutputReportByteLength
            }
            finally { HidNative.HidD_FreePreparsedData(pp); }
        }

        static string Describe(SafeFileHandle h)
        {
            var m = new StringBuilder(128); var p = new StringBuilder(128);
            HidNative.HidD_GetManufacturerString(h, m, 256);
            HidNative.HidD_GetProductString(h, p, 256);
            return (m + " " + p).Trim();
        }

        /// <summary>Sends report ID + payload, padded to the device's output report length.</summary>
        public void Write(byte reportId, byte[] payload)
        {
            var buf = new byte[Math.Max(outLen, payload.Length + 1)];
            buf[0] = reportId;
            Array.Copy(payload, 0, buf, 1, payload.Length);
            int written;
            if (HidNative.WriteFile(handle, buf, outLen, out written, IntPtr.Zero)) return;
            int err = Marshal.GetLastWin32Error();
            if (HidNative.HidD_SetOutputReport(handle, buf, outLen)) return;   // devices without an interrupt OUT pipe
            throw new Win32Exception(err);
        }

        public void Dispose() { handle.Dispose(); }
    }
}
