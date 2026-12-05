using System.Runtime.InteropServices;
using System.Text;
using GvRv.Core.Services;

namespace GvRv.Services;

/// <summary>
/// Automatically dismisses the GeoVision codec Defog/Stabilization modal dialog (ID 2106)
/// inside the current gv-rv process so playback is never interrupted by codec popups.
/// </summary>
public sealed class CodecDialogSuppressor : IDisposable
{
    private const uint EventObjectShow = 0x8002;
    private const uint WineventOutOfContext = 0x0000;
    private const int ObjidWindow = 0;
    private const int ChildIdSelf = 0;
    private const uint WmCommand = 0x0111;
    private const int SwHide = 0;
    private static readonly IntPtr IdCancel = new(2);

    private readonly WinEventDelegate _callback;
    private IntPtr _hookHandle;
    private bool _disposed;

    public CodecDialogSuppressor()
    {
        _callback = OnWinEvent;
        _hookHandle = SetWinEventHook(
            EventObjectShow,
            EventObjectShow,
            IntPtr.Zero,
            _callback,
            (uint)Environment.ProcessId,
            0,
            WineventOutOfContext);
    }

    private void OnWinEvent(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime)
    {
        if (_disposed ||
            eventType != EventObjectShow ||
            idObject != ObjidWindow ||
            idChild != ChildIdSelf ||
            hwnd == IntPtr.Zero)
        {
            return;
        }

        var className = ReadClassName(hwnd);
        if (!string.Equals(className, "#32770", StringComparison.Ordinal))
        {
            return;
        }

        var title = ReadWindowText(hwnd);
        if (!string.IsNullOrWhiteSpace(title))
        {
            return;
        }

        var childTexts = CollectChildTexts(hwnd);
        if (!CodecDialogMatcher.IsGeoCodecDefogDialog(className, title, childTexts))
        {
            return;
        }

        ShowWindow(hwnd, SwHide);
        PostMessage(hwnd, WmCommand, IdCancel, IntPtr.Zero);
    }

    private static string ReadClassName(IntPtr hwnd)
    {
        var sb = new StringBuilder(64);
        var len = GetClassName(hwnd, sb, sb.Capacity);
        return len > 0 ? sb.ToString(0, len) : string.Empty;
    }

    private static string ReadWindowText(IntPtr hwnd)
    {
        var len = GetWindowTextLength(hwnd);
        if (len <= 0 || len > 512)
        {
            return string.Empty;
        }

        var sb = new StringBuilder(len + 1);
        var read = GetWindowText(hwnd, sb, sb.Capacity);
        return read > 0 ? sb.ToString(0, read) : string.Empty;
    }

    private static List<string> CollectChildTexts(IntPtr parentHwnd)
    {
        var texts = new List<string>(8);
        EnumChildWindows(parentHwnd, (childHwnd, _) =>
        {
            var text = ReadWindowText(childHwnd);
            if (!string.IsNullOrWhiteSpace(text))
            {
                texts.Add(text);
            }
            return true;
        }, IntPtr.Zero);
        return texts;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_hookHandle != IntPtr.Zero)
        {
            UnhookWinEvent(_hookHandle);
            _hookHandle = IntPtr.Zero;
        }
    }

    private delegate void WinEventDelegate(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime);

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(
        uint eventMin,
        uint eventMax,
        IntPtr hmodWinEventProc,
        WinEventDelegate lpfnWinEventProc,
        uint idProcess,
        uint idThread,
        uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(IntPtr hWinEventHook);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLength(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(IntPtr hWndParent, EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
}
