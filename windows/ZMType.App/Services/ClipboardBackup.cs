using System.Runtime.InteropServices;
using System.Text;

namespace ZMType.App.Services;

/// <summary>
/// Lossless Windows clipboard snapshot and restore helper using Win32 HGLOBAL formats.
/// Preserves text, HTML, RTF, images (CF_DIB/PNG), file drops (CF_HDROP), and custom app formats.
/// </summary>
internal sealed class ClipboardSnapshot
{
    public List<(uint Format, byte[] Data)> Entries { get; } = [];
    public bool CapturedSuccessfully { get; init; }
}

internal static class ClipboardBackup
{
    private const int MaxClipboardRetries = 12;
    private const int RetryDelayMs = 10;
    private const ulong MaxSingleFormatBytes = 64UL * 1024 * 1024; // 64 MB safety guard

    public static uint GetSequenceNumber() => NativeMethods.GetClipboardSequenceNumber();

    public static ClipboardSnapshot Capture()
    {
        var entries = new List<(uint Format, byte[] Data)>();
        if (!TryOpenClipboard())
        {
            return new ClipboardSnapshot { CapturedSuccessfully = false };
        }

        try
        {
            uint format = 0;
            while ((format = NativeMethods.EnumClipboardFormats(format)) != 0)
            {
                if (IsUnsupportedGdiHandleFormat(format))
                {
                    continue;
                }

                var handle = NativeMethods.GetClipboardData(format);
                if (handle == IntPtr.Zero)
                {
                    continue;
                }

                var sizeUInt = NativeMethods.GlobalSize(handle).ToUInt64();
                if (sizeUInt == 0 || sizeUInt > MaxSingleFormatBytes)
                {
                    continue;
                }

                var ptr = NativeMethods.GlobalLock(handle);
                if (ptr == IntPtr.Zero)
                {
                    continue;
                }

                try
                {
                    var buffer = new byte[(int)sizeUInt];
                    Marshal.Copy(ptr, buffer, 0, buffer.Length);
                    entries.Add((format, buffer));
                }
                finally
                {
                    NativeMethods.GlobalUnlock(handle);
                }
            }
        }
        finally
        {
            NativeMethods.CloseClipboard();
        }

        var snapshot = new ClipboardSnapshot { CapturedSuccessfully = true };
        snapshot.Entries.AddRange(entries);
        return snapshot;
    }

    public static void Restore(ClipboardSnapshot snapshot)
    {
        if (!snapshot.CapturedSuccessfully)
        {
            return;
        }
        if (!TryOpenClipboard())
        {
            return;
        }

        try
        {
            NativeMethods.EmptyClipboard();
            foreach (var (format, data) in snapshot.Entries)
            {
                if (data.Length == 0)
                {
                    continue;
                }
                var hGlobal = NativeMethods.GlobalAlloc(NativeMethods.GMEM_MOVEABLE, (UIntPtr)data.Length);
                if (hGlobal == IntPtr.Zero)
                {
                    continue;
                }

                var ptr = NativeMethods.GlobalLock(hGlobal);
                if (ptr == IntPtr.Zero)
                {
                    NativeMethods.GlobalFree(hGlobal);
                    continue;
                }

                try
                {
                    Marshal.Copy(data, 0, ptr, data.Length);
                }
                finally
                {
                    NativeMethods.GlobalUnlock(hGlobal);
                }

                if (NativeMethods.SetClipboardData(format, hGlobal) == IntPtr.Zero)
                {
                    NativeMethods.GlobalFree(hGlobal);
                }
            }
        }
        finally
        {
            NativeMethods.CloseClipboard();
        }
    }

    public static string? GetUnicodeText()
    {
        if (!TryOpenClipboard())
        {
            return null;
        }
        try
        {
            var handle = NativeMethods.GetClipboardData(NativeMethods.CF_UNICODETEXT);
            if (handle == IntPtr.Zero)
            {
                return null;
            }
            var ptr = NativeMethods.GlobalLock(handle);
            if (ptr == IntPtr.Zero)
            {
                return null;
            }
            try
            {
                return Marshal.PtrToStringUni(ptr);
            }
            finally
            {
                NativeMethods.GlobalUnlock(handle);
            }
        }
        finally
        {
            NativeMethods.CloseClipboard();
        }
    }

    public static bool SetUnicodeText(string text)
    {
        if (!TryOpenClipboard())
        {
            return false;
        }
        try
        {
            NativeMethods.EmptyClipboard();
            var bytes = Encoding.Unicode.GetBytes(text + "\0");
            var hGlobal = NativeMethods.GlobalAlloc(NativeMethods.GMEM_MOVEABLE, (UIntPtr)bytes.Length);
            if (hGlobal == IntPtr.Zero)
            {
                return false;
            }
            var ptr = NativeMethods.GlobalLock(hGlobal);
            if (ptr == IntPtr.Zero)
            {
                NativeMethods.GlobalFree(hGlobal);
                return false;
            }
            try
            {
                Marshal.Copy(bytes, 0, ptr, bytes.Length);
            }
            finally
            {
                NativeMethods.GlobalUnlock(hGlobal);
            }

            if (NativeMethods.SetClipboardData(NativeMethods.CF_UNICODETEXT, hGlobal) == IntPtr.Zero)
            {
                NativeMethods.GlobalFree(hGlobal);
                return false;
            }
            return true;
        }
        finally
        {
            NativeMethods.CloseClipboard();
        }
    }

    private static bool TryOpenClipboard()
    {
        for (var i = 0; i < MaxClipboardRetries; i++)
        {
            if (NativeMethods.OpenClipboard(IntPtr.Zero))
            {
                return true;
            }
            Thread.Sleep(RetryDelayMs);
        }
        return false;
    }

    private static bool IsUnsupportedGdiHandleFormat(uint format) => format switch
    {
        // GDI handles cannot be copied via GlobalLock; CF_DIB / CF_DIBV5 preserve bitmap data cleanly
        // and Windows auto-synthesizes CF_BITMAP from CF_DIB on demand.
        NativeMethods.CF_BITMAP => true,
        NativeMethods.CF_METAFILEPICT => true,
        NativeMethods.CF_PALETTE => true,
        NativeMethods.CF_ENHMETAFILE => true,
        NativeMethods.CF_OWNERDISPLAY => true,
        NativeMethods.CF_DSPTEXT => true,
        NativeMethods.CF_DSPBITMAP => true,
        NativeMethods.CF_DSPMETAFILEPICT => true,
        NativeMethods.CF_DSPENHMETAFILE => true,
        _ => false
    };
}
