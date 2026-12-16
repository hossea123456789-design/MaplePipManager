using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;

namespace CropPipViewer;

public partial class MainWindow
{
    private const int PipHotkeyId = 0x5049;
    private const int WmHotkey = 0x0312;
    private const uint ModNoRepeat = 0x4000;
    private HwndSource? _pipHotkeySource;
    private bool _pipHotkeyCapturing;
    private bool _pipHotkeyRegistered;
    private bool _pipHotkeyAwaitRelease;
    private readonly DispatcherTimer _pipHotkeyReleaseTimer = new() { Interval = TimeSpan.FromMilliseconds(25) };

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint vk);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr hwnd, int id);

    private void InitializePipHotkey()
    {
        if (_pipHotkeySource != null) return;
        _pipHotkeySource = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
        if (_pipHotkeySource == null) return;
        _pipHotkeySource.AddHook(PipHotkeyWndProc);
        RegisterPipHotkey();
        _pipHotkeyReleaseTimer.Tick += (_,_) =>
        {
            if ((NativeMethods.GetAsyncKeyState(_settings.PipToggleHotkeyVirtualKey) & 0x8000) != 0) return;
            _pipHotkeyAwaitRelease = false;
            _pipHotkeyReleaseTimer.Stop();
        };
        Closing += (_,_) =>
        {
            _pipHotkeyReleaseTimer.Stop();
            UnregisterPipHotkey();
            _pipHotkeySource?.RemoveHook(PipHotkeyWndProc);
            _pipHotkeySource = null;
        };
        Deactivated += (_,_) =>
        {
            if (!_pipHotkeyCapturing) return;
            _pipHotkeyCapturing = false;
            RegisterPipHotkey();
        };
    }

    private IntPtr PipHotkeyHwnd => new WindowInteropHelper(this).Handle;
    private void UnregisterPipHotkey()
    {
        if (_pipHotkeyRegistered) UnregisterHotKey(PipHotkeyHwnd,PipHotkeyId);
        _pipHotkeyRegistered = false;
    }
    private string PipHotkeyLabel()
    {
        var mods = _settings.PipToggleHotkeyModifiers;
        var names = new List<string>();
        if ((mods & 2) != 0) names.Add("Ctrl");
        if ((mods & 4) != 0) names.Add("Shift");
        if ((mods & 1) != 0) names.Add("Alt");
        if ((mods & 8) != 0) names.Add("Win");
        names.Add(KeyInterop.KeyFromVirtualKey(_settings.PipToggleHotkeyVirtualKey).ToString());
        return string.Join(" + ",names);
    }
    private bool RegisterPipHotkey()
    {
        UnregisterPipHotkey();
        _pipHotkeyRegistered = _pipHotkeySource != null && RegisterHotKey(PipHotkeyHwnd,PipHotkeyId,(uint)(_settings.PipToggleHotkeyModifiers & 15)|ModNoRepeat,(uint)_settings.PipToggleHotkeyVirtualKey);
        PipHotkeyText.Text = PipHotkeyLabel() + (_pipHotkeyRegistered ? "" : " (등록 실패/충돌)");
        return _pipHotkeyRegistered;
    }
    private IntPtr PipHotkeyWndProc(IntPtr hwnd,int msg,IntPtr wParam,IntPtr lParam,ref bool handled)
    {
        if (msg == WmHotkey && wParam.ToInt32() == PipHotkeyId)
        {
            handled = true;
            if (!_pipHotkeyCapturing && !_pipHotkeyAwaitRelease && IsEnabled) TogglePipsUnlessResolutionBlocked("PIP 전역 단축키");
        }
        return IntPtr.Zero;
    }
    private void PipHotkeyChange_Click(object sender,RoutedEventArgs e)
    {
        UnregisterPipHotkey();
        _awaitingBurstTriggerKeyRole = null;
        _pipHotkeyCapturing = true;
        PipHotkeyText.Text = "키 조합 입력 · Esc 취소";
        Focus();
        Keyboard.Focus(this);
    }
    private bool TryCapturePipHotkey(KeyEventArgs e)
    {
        if (!_pipHotkeyCapturing) return false;
        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Escape)
        {
            _pipHotkeyCapturing = false;
            RegisterPipHotkey();
            return true;
        }
        if (IsModifierOnlyKey(key)) return true;
        var mods = (int)Keyboard.Modifiers & 15;
        var vk = KeyInterop.VirtualKeyFromKey(key);
        if (mods == 0 || vk <= 0)
        {
            PipHotkeyText.Text = "Ctrl/Shift/Alt/Win 중 하나 이상과 함께 입력";
            return true;
        }
        var oldMods = _settings.PipToggleHotkeyModifiers;
        var oldVk = _settings.PipToggleHotkeyVirtualKey;
        _settings.PipToggleHotkeyModifiers = mods;
        _settings.PipToggleHotkeyVirtualKey = vk;
        _pipHotkeyCapturing = false;
        _pipHotkeyAwaitRelease = true;
        _pipHotkeyReleaseTimer.Start();
        if (RegisterPipHotkey()) SaveSettings();
        else
        {
            _settings.PipToggleHotkeyModifiers = oldMods;
            _settings.PipToggleHotkeyVirtualKey = oldVk;
            RegisterPipHotkey();
            StatusText.Text = "단축키 등록 실패: 이미 사용 중인 조합입니다. 이전 설정을 유지합니다.";
        }
        return true;
    }
}
