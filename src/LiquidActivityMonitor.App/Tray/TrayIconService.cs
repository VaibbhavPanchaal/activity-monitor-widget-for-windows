using System.Runtime.InteropServices;
using System.Windows.Interop;
using LiquidActivityMonitor.Core.Formatting;
using LiquidActivityMonitor.Core.Models;

namespace LiquidActivityMonitor.App.Tray;

/// <summary>
/// Pure Win32 system tray icon + context menu (zero WinForms dependency).
/// </summary>
public sealed class TrayIconService : IDisposable
{
    private const int WM_TRAYICON = 0x8001;
    private const int WM_COMMAND = 0x0111;
    private const int WM_RBUTTONUP = 0x0205;
    private const int WM_LBUTTONDBLCLK = 0x0203;

    private const uint NIF_MESSAGE = 0x00000001;
    private const uint NIF_ICON = 0x00000002;
    private const uint NIF_TIP = 0x00000004;
    private const uint NIM_ADD = 0x00000000;
    private const uint NIM_MODIFY = 0x00000001;
    private const uint NIM_DELETE = 0x00000002;

    private const uint MF_STRING = 0x00000000;
    private const uint MF_SEPARATOR = 0x00000800;
    private const uint MF_CHECKED = 0x00000008;
    private const uint MF_UNCHECKED = 0x00000000;
    private const uint TPM_RIGHTALIGN = 0x0008;
    private const uint TPM_BOTTOMALIGN = 0x0020;

    private const int CMD_SIZE_SMALL = 1001;
    private const int CMD_SIZE_MEDIUM = 1002;
    private const int CMD_SIZE_LARGE = 1003;
    private const int CMD_TINT_AUTO = 1011;
    private const int CMD_TINT_DARK = 1012;
    private const int CMD_TINT_LIGHT = 1013;
    private const int CMD_FLOAT_TOP = 1020;
    private const int CMD_START_LOGIN = 1021;
    private const int CMD_RESET_POS = 1022;
    private const int CMD_QUIT = 1099;

    private readonly Func<WidgetSettings> _getSettings;
    private readonly Func<bool> _getStartAtLogin;
    private readonly Action<WidgetSizeMode> _onSizeSelected;
    private readonly Action<GlassTintMode> _onTintSelected;
    private readonly Action _onToggleFloat;
    private readonly Action _onToggleStartAtLogin;
    private readonly Action _onResetPosition;
    private readonly Action _onQuit;

    private HwndSource? _hwndSource;
    private IntPtr _iconHandle;
    private bool _added;
    private bool _disposed;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIcon(uint dwMessage, ref NOTIFYICONDATA lpData);

    [DllImport("user32.dll")]
    private static extern IntPtr LoadIcon(IntPtr hInstance, IntPtr lpIconName);

    [DllImport("user32.dll")]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenu(IntPtr hMenu, uint uFlags, UIntPtr uIDNewItem, string? lpNewItem);

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(IntPtr hMenu);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool TrackPopupMenu(IntPtr hMenu, uint uFlags, int x, int y, int nReserved, IntPtr hWnd, IntPtr prcRect);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

    public TrayIconService(
        Func<WidgetSettings> getSettings,
        Func<bool> getStartAtLogin,
        Action<WidgetSizeMode> onSizeSelected,
        Action<GlassTintMode> onTintSelected,
        Action onToggleFloat,
        Action onToggleStartAtLogin,
        Action onResetPosition,
        Action onQuit)
    {
        _getSettings = getSettings;
        _getStartAtLogin = getStartAtLogin;
        _onSizeSelected = onSizeSelected;
        _onTintSelected = onTintSelected;
        _onToggleFloat = onToggleFloat;
        _onToggleStartAtLogin = onToggleStartAtLogin;
        _onResetPosition = onResetPosition;
        _onQuit = onQuit;
    }

    public void Initialize(IntPtr ownerHwnd)
    {
        _hwndSource = HwndSource.FromHwnd(ownerHwnd);
        _hwndSource?.AddHook(WndProc);
        _iconHandle = LoadIcon(IntPtr.Zero, new IntPtr(32512)); // IDI_APPLICATION

        var nid = CreateNid(ownerHwnd, MetricFormatter.UnsampledTrayTooltip);
        _added = Shell_NotifyIcon(NIM_ADD, ref nid);
    }

    public void UpdateMetrics(LiveMetrics metrics)
    {
        if (_disposed || !_added || _hwndSource is null)
        {
            return;
        }

        string tip = MetricFormatter.FormatTrayTooltip(metrics);
        var nid = CreateNid(_hwndSource.Handle, tip);
        nid.uFlags = NIF_TIP;
        _ = Shell_NotifyIcon(NIM_MODIFY, ref nid);
    }

    private NOTIFYICONDATA CreateNid(IntPtr hwnd, string tooltip)
    {
        return new NOTIFYICONDATA
        {
            cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>(),
            hWnd = hwnd,
            uID = 1,
            uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP,
            uCallbackMessage = WM_TRAYICON,
            hIcon = _iconHandle,
            szTip = tooltip.Length > 127 ? tooltip[..127] : tooltip,
            szInfo = string.Empty,
            szInfoTitle = string.Empty
        };
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_TRAYICON)
        {
            int mouseMsg = lParam.ToInt32();
            if (mouseMsg == WM_RBUTTONUP)
            {
                ShowContextMenu(hwnd);
                handled = true;
            }
            else if (mouseMsg == WM_LBUTTONDBLCLK)
            {
                _onToggleFloat();
                handled = true;
            }
        }
        else if (msg == WM_COMMAND)
        {
            int cmd = wParam.ToInt32() & 0xFFFF;
            switch (cmd)
            {
                case CMD_SIZE_SMALL: _onSizeSelected(WidgetSizeMode.Small); handled = true; break;
                case CMD_SIZE_MEDIUM: _onSizeSelected(WidgetSizeMode.Medium); handled = true; break;
                case CMD_SIZE_LARGE: _onSizeSelected(WidgetSizeMode.Large); handled = true; break;
                case CMD_TINT_AUTO: _onTintSelected(GlassTintMode.Auto); handled = true; break;
                case CMD_TINT_DARK: _onTintSelected(GlassTintMode.DarkFrost); handled = true; break;
                case CMD_TINT_LIGHT: _onTintSelected(GlassTintMode.LightFrost); handled = true; break;
                case CMD_FLOAT_TOP: _onToggleFloat(); handled = true; break;
                case CMD_START_LOGIN: _onToggleStartAtLogin(); handled = true; break;
                case CMD_RESET_POS: _onResetPosition(); handled = true; break;
                case CMD_QUIT: _onQuit(); handled = true; break;
            }
        }

        return IntPtr.Zero;
    }

    private void ShowContextMenu(IntPtr hwnd)
    {
        IntPtr menu = CreatePopupMenu();
        if (menu == IntPtr.Zero)
        {
            return;
        }

        try
        {
            WidgetSettings s = _getSettings();
            AppendItem(menu, CMD_SIZE_SMALL, "Size: Small", s.SizeMode == WidgetSizeMode.Small);
            AppendItem(menu, CMD_SIZE_MEDIUM, "Size: Medium", s.SizeMode == WidgetSizeMode.Medium);
            AppendItem(menu, CMD_SIZE_LARGE, "Size: Large", s.SizeMode == WidgetSizeMode.Large);
            AppendMenu(menu, MF_SEPARATOR, UIntPtr.Zero, null);

            AppendItem(menu, CMD_TINT_AUTO, "Glass: Auto", s.GlassTint == GlassTintMode.Auto);
            AppendItem(menu, CMD_TINT_DARK, "Glass: Dark Frost", s.GlassTint == GlassTintMode.DarkFrost);
            AppendItem(menu, CMD_TINT_LIGHT, "Glass: Light Frost", s.GlassTint == GlassTintMode.LightFrost);
            AppendMenu(menu, MF_SEPARATOR, UIntPtr.Zero, null);

            AppendItem(menu, CMD_FLOAT_TOP, "Float Above Windows", s.FloatOnTop);
            AppendItem(menu, CMD_START_LOGIN, "Start at Login", _getStartAtLogin());
            AppendItem(menu, CMD_RESET_POS, "Reset Position (Top Right)", false);
            AppendMenu(menu, MF_SEPARATOR, UIntPtr.Zero, null);
            AppendItem(menu, CMD_QUIT, "Quit Activity Widget", false);

            GetCursorPos(out POINT pt);
            SetForegroundWindow(hwnd);
            TrackPopupMenu(menu, TPM_RIGHTALIGN | TPM_BOTTOMALIGN, pt.X, pt.Y, 0, hwnd, IntPtr.Zero);
            PostMessage(hwnd, 0, IntPtr.Zero, IntPtr.Zero);
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    private static void AppendItem(IntPtr menu, int id, string label, bool checkedState)
    {
        uint flags = MF_STRING | (checkedState ? MF_CHECKED : MF_UNCHECKED);
        AppendMenu(menu, flags, (UIntPtr)(uint)id, label);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_added && _hwndSource is not null)
        {
            var nid = CreateNid(_hwndSource.Handle, string.Empty);
            _ = Shell_NotifyIcon(NIM_DELETE, ref nid);
            _added = false;
        }

        _hwndSource?.RemoveHook(WndProc);
        _hwndSource = null;
    }
}
