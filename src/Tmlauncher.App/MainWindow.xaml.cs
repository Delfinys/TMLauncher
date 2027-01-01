using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Tmlauncher.App.ViewModels;
using Tmlauncher.Core.Logging;

namespace Tmlauncher.App;

public partial class MainWindow : Window
{
    private const int WM_GETMINMAXINFO = 0x0024;
    private const uint MONITOR_DEFAULTTONEAREST = 0x00000002;

    private readonly MainViewModel _viewModel;

    public MainWindow(MainViewModel viewModel, LauncherLog log)
    {
        _viewModel = viewModel;
        InitializeComponent();
        DataContext = viewModel;
        FitToWorkArea();
        SourceInitialized += (_, _) => AttachWindow(log);
    }

    /// <summary>
    /// Окно не должно выходить за рабочую область: иначе при масштабировании
    /// (125–150 %) или на маленьком экране обрезаются сайдбар и правая колонка.
    /// </summary>
    private void FitToWorkArea()
    {
        var area = SystemParameters.WorkArea;
        var maxWidth = Math.Max(760, area.Width - 16);
        var maxHeight = Math.Max(560, area.Height - 16);

        MinWidth = Math.Min(MinWidth, maxWidth);
        MinHeight = Math.Min(MinHeight, maxHeight);

        Width = Math.Min(Math.Max(Width, MinWidth), maxWidth);
        Height = Math.Min(Math.Max(Height, MinHeight), maxHeight);

        Left = area.Left + (area.Width - Width) / 2;
        Top = area.Top + (area.Height - Height) / 2;
    }

    private void AttachWindow(LauncherLog log)
    {
        var handle = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(handle)?.AddHook(WndProc);

        var area = SystemParameters.WorkArea;
        var dpi = VisualTreeHelper.GetDpi(this);
        log.Info($"[ui] окно {Width:0}x{Height:0} @ {Left:0},{Top:0}; " +
                 $"рабочая область {area.Width:0}x{area.Height:0}; DPI {dpi.DpiScaleX:0.##}");
    }

    /// <summary>
    /// WPF с WindowChrome при развороте даёт окну размер экрана плюс толщину
    /// ResizeBorderThickness и ставит его в отрицательные координаты — из-за этого
    /// обрезаются левый сайдбар, правая колонка и низ окна. Возвращаем рамку
    /// развёрнутого окна в рабочую область монитора.
    /// </summary>
    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != WM_GETMINMAXINFO)
            return IntPtr.Zero;

        var monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        if (monitor == IntPtr.Zero)
            return IntPtr.Zero;

        var monitorInfo = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(monitor, ref monitorInfo))
            return IntPtr.Zero;

        var work = monitorInfo.rcWork;
        var screen = monitorInfo.rcMonitor;
        var mmi = Marshal.PtrToStructure<MINMAXINFO>(lParam);

        mmi.ptMaxPosition.X = work.Left - screen.Left;
        mmi.ptMaxPosition.Y = work.Top - screen.Top;
        mmi.ptMaxSize.X = work.Right - work.Left;
        mmi.ptMaxSize.Y = work.Bottom - work.Top;
        mmi.ptMaxTrackSize.X = work.Right - work.Left;
        mmi.ptMaxTrackSize.Y = work.Bottom - work.Top;

        Marshal.StructureToPtr(mmi, lParam, true);
        handled = true;
        return IntPtr.Zero;
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left)
            return;

        if (e.ClickCount == 2)
        {
            ToggleMaximize();
            return;
        }

        try
        {
            DragMove();
        }
        catch
        {
            // DragMove может бросить, если кнопка уже отпущена
        }
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) =>
        SystemCommands.MinimizeWindow(this);

    private void Maximize_Click(object sender, RoutedEventArgs e) => ToggleMaximize();

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void ToggleMaximize()
    {
        if (WindowState == WindowState.Maximized)
            SystemCommands.RestoreWindow(this);
        else
            SystemCommands.MaximizeWindow(this);
    }

    private void Window_StateChanged(object? sender, EventArgs e)
    {
        if (MaximizeButton is null)
            return;

        MaximizeButton.Content = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
    }

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        _viewModel.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MINMAXINFO
    {
        public POINT ptReserved;
        public POINT ptMaxSize;
        public POINT ptMaxPosition;
        public POINT ptMinTrackSize;
        public POINT ptMaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);
}