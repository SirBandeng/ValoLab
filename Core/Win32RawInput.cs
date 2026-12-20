using System;
using System.Runtime.InteropServices;

namespace ValoLab.Core;

/// <summary>
/// Pembaca raw mouse counts (WM_INPUT) langsung dari Win32 via subclassing HWND ValoLab.
/// Hanya aktif saat jendela aplikasi sedang fokus (tanpa RIDEV_INPUTSINK / global hook).
/// </summary>
public sealed class Win32RawInput : IDisposable
{
    private const int GwlWndProc = -4;
    private const uint WmInput = 0x00FF;
    private const uint RidInput = 0x10000003;
    private const uint RimTypeMouse = 0;
    private const ushort MouseMoveAbsolute = 0x01;

    private delegate nint WndProcDelegate(nint hWnd, uint msg, nint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputDevice
    {
        public ushort usUsagePage;
        public ushort usUsage;
        public uint dwFlags;
        public nint hwndTarget;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputHeader
    {
        public uint dwType;
        public uint dwSize;
        public nint hDevice;
        public nint wParam;
    }

    [DllImport("user32.dll")]
    private static extern nint GetActiveWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint FindWindowW(string? lpClassName, string lpWindowName);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterRawInputDevices(
        RawInputDevice[] pRawInputDevices, uint uiNumDevices, uint cbSize);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetRawInputData(
        nint hRawInput, uint uiCommand, byte[]? pData, ref uint pcbSize, uint cbSizeHeader);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern nint SetWindowLongPtrW(nint hWnd, int nIndex, nint dwNewLong);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
    private static extern nint SetWindowLongW(nint hWnd, int nIndex, nint dwNewLong);

    [DllImport("user32.dll")]
    private static extern nint CallWindowProcW(
        nint lpPrevWndFunc, nint hWnd, uint msg, nint wParam, nint lParam);

    private readonly int _headerSize = Marshal.SizeOf<RawInputHeader>();
    private byte[] _rawBuffer = new byte[128];

    private nint _hwnd;
    private nint _origWndProc;
    private WndProcDelegate? _wndProcDelegate; // Wajib disimpan agar tidak di-GC
    private long _accumX;
    private long _accumY;

    public bool IsAttached { get; private set; }
    public bool CaptureEnabled { get; set; }

    public bool Attach(string windowTitle)
    {
        if (!OperatingSystem.IsWindows() || IsAttached)
            return IsAttached;

        _hwnd = GetActiveWindow();
        if (_hwnd == 0)
            _hwnd = FindWindowW(null, windowTitle);

        if (_hwnd == 0)
            return false;

        var devices = new RawInputDevice[]
        {
            new()
            {
                usUsagePage = 0x01, // Generic Desktop Controls
                usUsage = 0x02,     // Mouse
                dwFlags = 0,        // Hanya saat foreground
                hwndTarget = _hwnd
            }
        };

        RegisterRawInputDevices(devices, 1, (uint)Marshal.SizeOf<RawInputDevice>());

        _wndProcDelegate = SubclassWndProc;
        nint newProcPtr = Marshal.GetFunctionPointerForDelegate(_wndProcDelegate);
        _origWndProc = SetWndProc(_hwnd, newProcPtr);
        IsAttached = _origWndProc != 0;
        return IsAttached;
    }

    public (long dx, long dy) ConsumeDelta()
    {
        long dx = _accumX;
        long dy = _accumY;
        _accumX = 0;
        _accumY = 0;
        return (dx, dy);
    }

    public void ResetAccumulator()
    {
        _accumX = 0;
        _accumY = 0;
    }

    private nint SubclassWndProc(nint hWnd, uint msg, nint wParam, nint lParam)
    {
        if (msg == WmInput && CaptureEnabled)
            ReadRawMouseMessage(lParam);

        return CallWindowProcW(_origWndProc, hWnd, msg, wParam, lParam);
    }

    private void ReadRawMouseMessage(nint hRawInput)
    {
        uint dataSize = 0;
        uint query = GetRawInputData(hRawInput, RidInput, null, ref dataSize, (uint)_headerSize);
        if (query != 0 || dataSize < _headerSize + 20 || dataSize > 4096)
            return;

        if (_rawBuffer.Length < dataSize)
            _rawBuffer = new byte[dataSize];

        uint read = GetRawInputData(hRawInput, RidInput, _rawBuffer, ref dataSize, (uint)_headerSize);
        if (read != dataSize)
            return;

        uint dwType = BitConverter.ToUInt32(_rawBuffer, 0);
        if (dwType != RimTypeMouse)
            return;

        ushort usFlags = BitConverter.ToUInt16(_rawBuffer, _headerSize);
        if ((usFlags & MouseMoveAbsolute) != 0)
            return;

        // Offset RAWMOUSE: lLastX = +12, lLastY = +16 setelah RAWINPUTHEADER
        int lastX = BitConverter.ToInt32(_rawBuffer, _headerSize + 12);
        int lastY = BitConverter.ToInt32(_rawBuffer, _headerSize + 16);

        _accumX += lastX;
        _accumY += lastY;
    }

    private static nint SetWndProc(nint hwnd, nint newProc)
        => nint.Size == 8
            ? SetWindowLongPtrW(hwnd, GwlWndProc, newProc)
            : SetWindowLongW(hwnd, GwlWndProc, newProc);

    public void Dispose()
    {
        if (IsAttached && _hwnd != 0 && _origWndProc != 0)
            SetWndProc(_hwnd, _origWndProc);

        IsAttached = false;
        _origWndProc = 0;
        _hwnd = 0;
    }
}