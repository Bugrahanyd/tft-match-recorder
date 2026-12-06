// ğ + ü birlikte: düşük seviye klavye kancası (WH_KEYBOARD_LL) kendi iş parçacığında.
// Tuşlar yutulmaz (oyuna geçer); iki tuş aynı anda basılıyken bir kez tetiklenir.
// Türkçe Q'da ğ = tarama kodu 0x1A (VK_OEM_4), ü = 0x1B (VK_OEM_6).
using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace TftKayit
{
    internal sealed class KlavyeKancasi : IDisposable
    {
        private const int WH_KEYBOARD_LL = 13;
        private const int WM_KEYDOWN = 0x100, WM_KEYUP = 0x101, WM_SYSKEYDOWN = 0x104, WM_SYSKEYUP = 0x105;
        private const uint WM_QUIT = 0x12;
        private const int SC_G = 0x1A, SC_U = 0x1B, VK_OEM_4 = 0xDB, VK_OEM_6 = 0xDD;

        private delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, HookProc fn, IntPtr hMod, uint threadId);
        [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hhk);
        [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] private static extern int GetMessage(out MSG msg, IntPtr hWnd, uint min, uint max);
        [DllImport("user32.dll")] private static extern bool PostThreadMessage(uint threadId, uint msg, IntPtr w, IntPtr l);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string name);

        [StructLayout(LayoutKind.Sequential)]
        private struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; }

        private readonly Action tetik;
        private readonly HookProc proc; // GC toplamasın diye alanda tutulur
        private readonly Thread is_;
        private uint isId;
        private IntPtr kanca;
        private bool gBasili, uBasili, atesLendi;

        public bool Kuruldu { get; private set; }

        public KlavyeKancasi(Action tetik)
        {
            this.tetik = tetik;
            proc = Geri;
            var hazir = new ManualResetEvent(false);
            is_ = new Thread(() =>
            {
                isId = GetCurrentThreadId();
                kanca = SetWindowsHookEx(WH_KEYBOARD_LL, proc, GetModuleHandle(null), 0);
                Kuruldu = kanca != IntPtr.Zero;
                hazir.Set();
                MSG m;
                while (GetMessage(out m, IntPtr.Zero, 0, 0) > 0) { }
                if (kanca != IntPtr.Zero) UnhookWindowsHookEx(kanca);
            }) { IsBackground = true, Name = "klavye-kancasi", Priority = ThreadPriority.Highest };
            is_.Start();
            hazir.WaitOne(3000);
        }

        private IntPtr Geri(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                int vk = Marshal.ReadInt32(lParam, 0);
                int sc = Marshal.ReadInt32(lParam, 4);
                int msg = (int)wParam;
                bool asagi = msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN;
                bool yukari = msg == WM_KEYUP || msg == WM_SYSKEYUP;
                bool g = sc == SC_G || (sc == 0 && vk == VK_OEM_4);
                bool u = sc == SC_U || (sc == 0 && vk == VK_OEM_6);
                if (g || u)
                {
                    if (asagi) { if (g) gBasili = true; else uBasili = true; }
                    else if (yukari) { if (g) gBasili = false; else uBasili = false; atesLendi = false; }
                    if (gBasili && uBasili && !atesLendi)
                    {
                        atesLendi = true;
                        ThreadPool.QueueUserWorkItem(_ => tetik());
                    }
                }
            }
            return CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
        }

        public void Dispose()
        {
            if (isId != 0) PostThreadMessage(isId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
            is_.Join(1000);
        }
    }
}
