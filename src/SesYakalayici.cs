// WASAPI ses yakalama: (1) yalnız tek bir sürecin (ve alt süreçlerinin) sesi, "process loopback";
// (2) mikrofon. Çıkan PCM (48 kHz, 16 bit) bir adlandırılmış boruya (ffmpeg girişi) duvar saatine
// kilitli yazılır: ses gelmezse sessizlik eklenir, saat kayarsa küçük düzeltme yapılır.
using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Threading;

namespace TftKayit
{
    internal sealed class SesYakalayici : IDisposable
    {
        public const int OrnekHizi = 48000;

        private readonly Func<IAudioClient> istemciAc;
        private readonly int kanal;
        private readonly string ad;
        private readonly NamedPipeServerStream boru;
        private readonly Thread is_;
        private volatile bool dur;
        private long t0Tick; // Stopwatch zamanı: zaman çizelgesinin sıfırı
        public string Hata { get; private set; }

        private SesYakalayici(string ad, string boruAdi, int kanal, Func<IAudioClient> istemciAc)
        {
            this.ad = ad;
            this.kanal = kanal;
            this.istemciAc = istemciAc;
            boru = new NamedPipeServerStream(boruAdi, PipeDirection.Out, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous, 0, 1 << 20);
            is_ = new Thread(Calis) { IsBackground = true, Name = "ses-" + ad, Priority = ThreadPriority.AboveNormal };
            is_.SetApartmentState(ApartmentState.MTA);
        }

        /// <summary>Yalnız verilen sürecin ses ağacı (Spotify vb. girmez).</summary>
        public static SesYakalayici SurecSesi(int pid, string boruAdi)
        {
            return new SesYakalayici("oyun", boruAdi, 2, () => Wasapi.SurecLoopbackAc(pid));
        }

        /// <summary>Mikrofon: adında 'istenen' geçen cihaz, yoksa DJI/Wireless, yoksa varsayılan.</summary>
        public static SesYakalayici Mikrofon(string istenen, string boruAdi)
        {
            SesYakalayici y = null;
            y = new SesYakalayici("mikrofon", boruAdi, 1, () =>
            {
                string isim;
                var cihaz = Wasapi.MikrofonBul(istenen, out isim);
                y.CihazAdi = isim;
                Gunluk.Yaz("Mikrofon: " + isim);
                return Wasapi.CihazIstemcisi(cihaz);
            });
            return y;
        }

        public string CihazAdi { get; private set; }

        /// <summary>ffmpeg boruya bağlanınca yazmaya başlar. t0: ortak sıfır noktası (Stopwatch tick).</summary>
        public void Baslat(Func<long> t0Al)
        {
            boru.BeginWaitForConnection(ar =>
            {
                try { boru.EndWaitForConnection(ar); }
                catch (Exception ex) { Hata = ex.Message; return; }
                t0Tick = t0Al();
                is_.Start();
            }, null);
        }

        private void Calis()
        {
            IAudioClient istemci = null;
            IAudioCaptureClient yakala = null;
            IntPtr olay = IntPtr.Zero;
            int blok = kanal * 2;
            byte[] tampon = new byte[OrnekHizi * blok]; // 1 sn
            byte[] sessiz = new byte[OrnekHizi / 10 * blok]; // 100 ms
            long yazilan = 0; // kare
            try
            {
                try
                {
                    istemci = istemciAc();
                    var bicim = Wasapi.Bicim(kanal);
                    IntPtr pBicim = Marshal.AllocHGlobal(Marshal.SizeOf(bicim));
                    try
                    {
                        Marshal.StructureToPtr(bicim, pBicim, false);
                        uint bayrak = Wasapi.AUDCLNT_STREAMFLAGS_EVENTCALLBACK | Wasapi.AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM |
                                      Wasapi.AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY;
                        if (kanal == 2) bayrak |= Wasapi.AUDCLNT_STREAMFLAGS_LOOPBACK;
                        Wasapi.Kontrol(istemci.Initialize(0, bayrak, 2000000, 0, pBicim, IntPtr.Zero), "Initialize");
                    }
                    finally { Marshal.FreeHGlobal(pBicim); }
                    olay = Wasapi.CreateEventW(IntPtr.Zero, false, false, null);
                    Wasapi.Kontrol(istemci.SetEventHandle(olay), "SetEventHandle");
                    Guid iid = typeof(IAudioCaptureClient).GUID;
                    object o;
                    Wasapi.Kontrol(istemci.GetService(ref iid, out o), "GetService");
                    yakala = (IAudioCaptureClient)o;
                    Wasapi.Kontrol(istemci.Start(), "Start");
                }
                catch (Exception ex)
                {
                    // Ses açılamazsa iz yine sessizlikle sürer; görüntü kaydı durmasın.
                    Hata = ex.Message;
                    Gunluk.Yaz(ad + " sesi açılamadı: " + ex.Message);
                    yakala = null;
                }

                long hedefGecikme = OrnekHizi * 30 / 1000;  // 30 ms: yakalama gecikmesi payı
                long tolerans = OrnekHizi * 60 / 1000;      // ±60 ms içinde düzeltme yapma
                while (!dur)
                {
                    if (olay != IntPtr.Zero) Wasapi.WaitForSingleObject(olay, 20);
                    else Thread.Sleep(20);

                    int dolu = 0;
                    if (yakala != null)
                    {
                        while (true)
                        {
                            uint paket;
                            if (yakala.GetNextPacketSize(out paket) != 0 || paket == 0) break;
                            IntPtr veri; uint kare, bay; ulong p1, p2;
                            if (yakala.GetBuffer(out veri, out kare, out bay, out p1, out p2) != 0) break;
                            int bayt = (int)kare * blok;
                            if (dolu + bayt > tampon.Length) Array.Resize(ref tampon, (dolu + bayt) * 2);
                            if ((bay & 0x2) != 0) Array.Clear(tampon, dolu, bayt); // AUDCLNT_BUFFERFLAGS_SILENT
                            else Marshal.Copy(veri, tampon, dolu, bayt);
                            dolu += bayt;
                            yakala.ReleaseBuffer(kare);
                        }
                    }

                    long beklenen = (Stopwatch.GetTimestamp() - t0Tick) * OrnekHizi / Stopwatch.Frequency - hedefGecikme;
                    long yeni = dolu / blok;
                    if (yazilan + yeni < beklenen - tolerans)
                    {
                        // Geride: önce sessizlik (oyun sessizken ses gelmez), sonra gelen ses.
                        long eksik = beklenen - (yazilan + yeni);
                        while (eksik > 0)
                        {
                            int n = (int)Math.Min(eksik, sessiz.Length / blok);
                            boru.Write(sessiz, 0, n * blok);
                            yazilan += n; eksik -= n;
                        }
                    }
                    else if (yazilan + yeni > beklenen + tolerans)
                    {
                        // İleride (ses saati duvar saatinden hızlı): fazlayı at.
                        long fazla = yazilan + yeni - beklenen;
                        long at = Math.Min(fazla, yeni);
                        int kalanBayt = (int)(yeni - at) * blok;
                        Buffer.BlockCopy(tampon, (int)at * blok, tampon, 0, kalanBayt);
                        dolu = kalanBayt; yeni -= at;
                    }
                    if (dolu > 0) { boru.Write(tampon, 0, dolu); yazilan += yeni; }
                }
            }
            catch (IOException) { /* ffmpeg kapandı */ }
            catch (ObjectDisposedException) { }
            catch (Exception ex) { Gunluk.Yaz(ad + " ses hatası: " + ex); }
            finally
            {
                try { if (istemci != null) istemci.Stop(); } catch { }
                if (yakala != null) Marshal.ReleaseComObject(yakala);
                if (istemci != null) Marshal.ReleaseComObject(istemci);
                if (olay != IntPtr.Zero) Wasapi.CloseHandle(olay);
            }
        }

        public void Dispose()
        {
            dur = true;
            if (is_.IsAlive) is_.Join(2000);
            try { boru.Dispose(); } catch { }
        }
    }

    // ---- COM arayüzleri ----

    [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioClient
    {
        [PreserveSig] int Initialize(int shareMode, uint streamFlags, long hnsBufferDuration, long hnsPeriodicity, IntPtr pFormat, IntPtr audioSessionGuid);
        [PreserveSig] int GetBufferSize(out uint frames);
        [PreserveSig] int GetStreamLatency(out long latency);
        [PreserveSig] int GetCurrentPadding(out uint padding);
        [PreserveSig] int IsFormatSupported(int shareMode, IntPtr pFormat, out IntPtr closest);
        [PreserveSig] int GetMixFormat(out IntPtr format);
        [PreserveSig] int GetDevicePeriod(out long def, out long min);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr handle);
        [PreserveSig] int GetService(ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
    }

    [ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioCaptureClient
    {
        [PreserveSig] int GetBuffer(out IntPtr data, out uint frames, out uint flags, out ulong devicePosition, out ulong qpcPosition);
        [PreserveSig] int ReleaseBuffer(uint frames);
        [PreserveSig] int GetNextPacketSize(out uint frames);
    }

    [ComImport, Guid("41D949AB-9862-444A-80F6-C261334DA5EB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IActivateAudioInterfaceCompletionHandler
    {
        void ActivateCompleted(IActivateAudioInterfaceAsyncOperation operation);
    }

    [ComImport, Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IActivateAudioInterfaceAsyncOperation
    {
        void GetActivateResult(out int activateResult, [MarshalAs(UnmanagedType.IUnknown)] out object activatedInterface);
    }

    [ComImport, Guid("94ea2b94-e9cc-49e0-c0ff-ee64ca8f5b90"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAgileObject { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
        [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore store);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out int state);
    }

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, IntPtr pv);
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PropertyKey { public Guid fmtid; public int pid; }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    internal struct WaveFormatEx
    {
        public ushort wFormatTag, nChannels;
        public uint nSamplesPerSec, nAvgBytesPerSec;
        public ushort nBlockAlign, wBitsPerSample, cbSize;
    }

    internal sealed class Tamamlandi : IActivateAudioInterfaceCompletionHandler, IAgileObject
    {
        public readonly ManualResetEvent Bitti = new ManualResetEvent(false);
        public void ActivateCompleted(IActivateAudioInterfaceAsyncOperation operation) { Bitti.Set(); }
    }

    internal static class Wasapi
    {
        public const uint AUDCLNT_STREAMFLAGS_LOOPBACK = 0x00020000;
        public const uint AUDCLNT_STREAMFLAGS_EVENTCALLBACK = 0x00040000;
        public const uint AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY = 0x08000000;
        public const uint AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM = 0x80000000;

        [DllImport("Mmdevapi.dll", ExactSpelling = true, PreserveSig = false)]
        private static extern void ActivateAudioInterfaceAsync([MarshalAs(UnmanagedType.LPWStr)] string deviceInterfacePath,
            [MarshalAs(UnmanagedType.LPStruct)] Guid riid, IntPtr activationParams,
            IActivateAudioInterfaceCompletionHandler completionHandler, out IActivateAudioInterfaceAsyncOperation operation);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr CreateEventW(IntPtr attr, bool manualReset, bool initialState, string name);
        [DllImport("kernel32.dll")] public static extern uint WaitForSingleObject(IntPtr handle, uint ms);
        [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr handle);
        [DllImport("ole32.dll")] private static extern int PropVariantClear(IntPtr pv);

        public static void Kontrol(int hr, string ne)
        {
            if (hr < 0) throw new COMException(ne + " başarısız (0x" + hr.ToString("X8") + ")", hr);
        }

        public static WaveFormatEx Bicim(int kanal)
        {
            return new WaveFormatEx
            {
                wFormatTag = 1, nChannels = (ushort)kanal, nSamplesPerSec = SesYakalayici.OrnekHizi,
                wBitsPerSample = 16, nBlockAlign = (ushort)(kanal * 2),
                nAvgBytesPerSec = (uint)(SesYakalayici.OrnekHizi * kanal * 2), cbSize = 0
            };
        }

        /// <summary>AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK + INCLUDE_TARGET_PROCESS_TREE.</summary>
        public static IAudioClient SurecLoopbackAc(int pid)
        {
            IntPtr parametre = Marshal.AllocHGlobal(12);
            IntPtr pv = Marshal.AllocHGlobal(8 + 2 * IntPtr.Size);
            try
            {
                Marshal.WriteInt32(parametre, 0, 1);   // ActivationType = PROCESS_LOOPBACK
                Marshal.WriteInt32(parametre, 4, pid); // TargetProcessId
                Marshal.WriteInt32(parametre, 8, 0);   // PROCESS_LOOPBACK_MODE_INCLUDE_TARGET_PROCESS_TREE
                for (int i = 0; i < 8 + 2 * IntPtr.Size; i += 4) Marshal.WriteInt32(pv, i, 0);
                Marshal.WriteInt16(pv, 0, 65);                   // VT_BLOB
                Marshal.WriteInt32(pv, 8, 12);                   // cbSize
                Marshal.WriteIntPtr(pv, 8 + IntPtr.Size, parametre); // pBlobData

                var isleyici = new Tamamlandi();
                IActivateAudioInterfaceAsyncOperation islem;
                ActivateAudioInterfaceAsync("VAD\\Process_Loopback", typeof(IAudioClient).GUID, pv, isleyici, out islem);
                if (!isleyici.Bitti.WaitOne(5000)) throw new TimeoutException("Süreç sesi 5 sn içinde açılamadı");
                int hr; object arayuz;
                islem.GetActivateResult(out hr, out arayuz);
                Kontrol(hr, "Süreç sesi (process loopback)");
                return (IAudioClient)arayuz;
            }
            finally
            {
                Marshal.FreeHGlobal(pv);
                Marshal.FreeHGlobal(parametre);
            }
        }

        public static IMMDevice MikrofonBul(string istenen, out string bulunanAd)
        {
            var sinif = Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"));
            var numaralayici = (IMMDeviceEnumerator)Activator.CreateInstance(sinif);
            IMMDeviceCollection liste;
            Kontrol(numaralayici.EnumAudioEndpoints(1 /*eCapture*/, 1 /*ACTIVE*/, out liste), "EnumAudioEndpoints");
            uint sayi;
            liste.GetCount(out sayi);
            string[] aranan = string.IsNullOrWhiteSpace(istenen)
                ? new[] { "DJI", "Wireless" }
                : new[] { istenen.Trim() };
            foreach (var kelime in aranan)
            {
                for (uint i = 0; i < sayi; i++)
                {
                    IMMDevice d;
                    if (liste.Item(i, out d) != 0) continue;
                    string isim = CihazAdi(d);
                    if (isim.IndexOf(kelime, StringComparison.OrdinalIgnoreCase) >= 0) { bulunanAd = isim; return d; }
                }
            }
            IMMDevice varsayilan;
            Kontrol(numaralayici.GetDefaultAudioEndpoint(1, 0 /*eConsole*/, out varsayilan), "Varsayılan mikrofon");
            bulunanAd = CihazAdi(varsayilan);
            return varsayilan;
        }

        public static string CihazAdi(IMMDevice d)
        {
            IPropertyStore ps;
            if (d.OpenPropertyStore(0, out ps) != 0) return "";
            var anahtar = new PropertyKey { fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), pid = 14 };
            IntPtr pv = Marshal.AllocHGlobal(8 + 2 * IntPtr.Size);
            try
            {
                for (int i = 0; i < 8 + 2 * IntPtr.Size; i += 4) Marshal.WriteInt32(pv, i, 0);
                if (ps.GetValue(ref anahtar, pv) != 0) return "";
                string s = Marshal.ReadInt16(pv) == 31 /*VT_LPWSTR*/ ? Marshal.PtrToStringUni(Marshal.ReadIntPtr(pv, 8)) : "";
                PropVariantClear(pv);
                return s ?? "";
            }
            finally { Marshal.FreeHGlobal(pv); Marshal.ReleaseComObject(ps); }
        }

        public static IAudioClient CihazIstemcisi(IMMDevice d)
        {
            Guid iid = typeof(IAudioClient).GUID;
            object o;
            Kontrol(d.Activate(ref iid, 0x17 /*CLSCTX_ALL*/, IntPtr.Zero, out o), "Mikrofon Activate");
            return (IAudioClient)o;
        }
    }
}
