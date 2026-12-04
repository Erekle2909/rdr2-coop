// Puts a line of text on the Windows clipboard (the co-op menu's "Invite friends" row: the host pastes the address
// in a chat). Plain user32 calls: no WinForms Clipboard, which needs an STA thread and isn't in the net9 shim.
using System;
using System.Runtime.InteropServices;

namespace RDR2Coop.Mod
{
    static class ClipboardText
    {
        const uint CfUnicodeText = 13, GmemMoveable = 0x0002;

        [DllImport("user32.dll", SetLastError = true)] static extern bool OpenClipboard(IntPtr owner);
        [DllImport("user32.dll", SetLastError = true)] static extern bool CloseClipboard();
        [DllImport("user32.dll", SetLastError = true)] static extern bool EmptyClipboard();
        [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetClipboardData(uint format, IntPtr data);
        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);
        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr GlobalLock(IntPtr mem);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool GlobalUnlock(IntPtr mem);
        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr GlobalFree(IntPtr mem);

        /// <summary>True when the text is on the clipboard.</summary>
        public static bool Set(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            try
            {
                if (!OpenClipboard(IntPtr.Zero)) return false;
                try
                {
                    EmptyClipboard();
                    int bytes = (text.Length + 1) * 2;
                    IntPtr mem = GlobalAlloc(GmemMoveable, (UIntPtr)(uint)bytes);
                    if (mem == IntPtr.Zero) return false;
                    IntPtr p = GlobalLock(mem);
                    if (p == IntPtr.Zero) { GlobalFree(mem); return false; }
                    Marshal.Copy(text.ToCharArray(), 0, p, text.Length);
                    Marshal.WriteInt16(p, text.Length * 2, 0);
                    GlobalUnlock(mem);
                    if (SetClipboardData(CfUnicodeText, mem) == IntPtr.Zero) { GlobalFree(mem); return false; }   // the system owns it once set
                    return true;
                }
                finally { CloseClipboard(); }
            }
            catch (Exception e) { CoopScript.Log("clipboard: " + e.Message); return false; }
        }
    }
}
