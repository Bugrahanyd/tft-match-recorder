// Oyun penceresi hangi ekrandaysa o ekranın DXGI kartı + çıkış numarasını bulur (21 Kas: çift monitör;
// üstteki ekran NVIDIA'ya, laptop ekranı AMD'ye bağlı). ddagrab yalnız verilen kartın çıkışlarını görebilir:
// ffmpeg'e -init_hw_device d3d11va=<kart> ile kart, output_idx ile çıkış verilir. Kart sırası ffmpeg'inkiyle
// aynı (ikisi de IDXGIFactory::EnumAdapters).
using System;
using System.Runtime.InteropServices;
using System.Text;

namespace TftKayit
{
    internal sealed class Ekran
    {
        public int Kart;          // DXGI kart sırası
        public int Cikis;         // o karttaki çıkış sırası (ddagrab output_idx)
        public bool Nvidia;
        public string Ad = "";    // \\.\DISPLAY6 gibi
        public string KartAdi = "";

        public override string ToString()
        {
            return Ad + " (kart " + Kart + " " + KartAdi + ", çıkış " + Cikis + ")";
        }
    }

    internal static class EkranSecici
    {
        /// <summary>pid'in en büyük görünür penceresinin ekranı; pencere yoksa ana ekran. Bulunamazsa null.</summary>
        public static Ekran Bul(int pid)
        {
            IntPtr monitor = IntPtr.Zero;
            try
            {
                IntPtr pencere = EnBuyukPencere(pid);
                monitor = pencere != IntPtr.Zero
                    ? MonitorFromWindow(pencere, MONITOR_DEFAULTTOPRIMARY)
                    : MonitorFromWindow(IntPtr.Zero, MONITOR_DEFAULTTOPRIMARY);
            }
            catch { }
            if (monitor == IntPtr.Zero) return null;
            try { return Esle(monitor); }
            catch (Exception e) { Gunluk.Yaz("Ekran seçilemedi: " + e.Message); return null; }
        }

        private static IntPtr EnBuyukPencere(int pid)
        {
            IntPtr enIyi = IntPtr.Zero;
            long enBuyuk = 0;
            EnumWindows((h, _) =>
            {
                uint p;
                GetWindowThreadProcessId(h, out p);
                RECT r;
                if (p == (uint)pid && IsWindowVisible(h) && !IsIconic(h) && GetWindowRect(h, out r))
                {
                    long alan = (long)(r.Right - r.Left) * (r.Bottom - r.Top);
                    if (alan > enBuyuk) { enBuyuk = alan; enIyi = h; }
                }
                return true;
            }, IntPtr.Zero);
            return enIyi;
        }

        private static Ekran Esle(IntPtr monitor)
        {
            Guid iid = new Guid("7b7166ec-21c7-44ae-b21a-c9ae321ae369"); // IDXGIFactory
            IntPtr fabrika;
            Hr(CreateDXGIFactory1(ref iid, out fabrika));
            try
            {
                for (uint k = 0; ; k++)
                {
                    IntPtr kart;
                    if (Cagir<EnumFn>(fabrika, 7)(fabrika, k, out kart) != 0) break; // EnumAdapters; DXGI_ERROR_NOT_FOUND = son
                    try
                    {
                        var kd = new byte[KartDescBoyut];
                        var kh = GCHandle.Alloc(kd, GCHandleType.Pinned);
                        try { Hr(Cagir<DescFn>(kart, 8)(kart, kh.AddrOfPinnedObject())); } // IDXGIAdapter::GetDesc
                        finally { kh.Free(); }
                        string kartAdi = Encoding.Unicode.GetString(kd, 0, 256).TrimEnd('\0');
                        uint vendor = BitConverter.ToUInt32(kd, 256);

                        for (uint c = 0; ; c++)
                        {
                            IntPtr cikis;
                            if (Cagir<EnumFn>(kart, 7)(kart, c, out cikis) != 0) break; // IDXGIAdapter::EnumOutputs
                            try
                            {
                                var od = new byte[CikisDescBoyut];
                                var oh = GCHandle.Alloc(od, GCHandleType.Pinned);
                                try { Hr(Cagir<DescFn>(cikis, 7)(cikis, oh.AddrOfPinnedObject())); } // IDXGIOutput::GetDesc
                                finally { oh.Free(); }
                                IntPtr hmon = new IntPtr(BitConverter.ToInt64(od, 88));
                                if (hmon == monitor)
                                    return new Ekran
                                    {
                                        Kart = (int)k, Cikis = (int)c, Nvidia = vendor == 0x10DE, KartAdi = kartAdi,
                                        Ad = Encoding.Unicode.GetString(od, 0, 64).TrimEnd('\0')
                                    };
                            }
                            finally { Birak(cikis); }
                        }
                    }
                    finally { Birak(kart); }
                }
            }
            finally { Birak(fabrika); }
            return null;
        }

        // DXGI_ADAPTER_DESC: WCHAR Description[128], UINT VendorId, ... (toplam 304, x64)
        private const int KartDescBoyut = 304;
        // DXGI_OUTPUT_DESC: WCHAR DeviceName[32], RECT, BOOL, ROTATION, HMONITOR@88 (toplam 96, x64)
        private const int CikisDescBoyut = 96;

        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int EnumFn(IntPtr self, uint i, out IntPtr o);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int DescFn(IntPtr self, IntPtr desc);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate uint ReleaseFn(IntPtr self);

        private static T Cagir<T>(IntPtr nesne, int yuva) where T : class
        {
            IntPtr vtablo = Marshal.ReadIntPtr(nesne);
            return (T)(object)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(vtablo, yuva * IntPtr.Size), typeof(T));
        }

        private static void Birak(IntPtr nesne)
        {
            if (nesne != IntPtr.Zero) Cagir<ReleaseFn>(nesne, 2)(nesne);
        }

        private static void Hr(int hr)
        {
            if (hr < 0) throw new Exception("DXGI 0x" + hr.ToString("x8"));
        }

        private const uint MONITOR_DEFAULTTOPRIMARY = 1;
        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
        private delegate bool EnumWindowsProc(IntPtr h, IntPtr l);
        [DllImport("dxgi.dll")] private static extern int CreateDXGIFactory1(ref Guid riid, out IntPtr factory);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr l);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
    }
}
