using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace CropPipViewer;

public partial class MainWindow
{
    // Global UI preference (not preset-specific): when enabled, combat PiPs are only
    // visible while the selected MapleStory process or this manager process is foreground.
    private readonly DispatcherTimer _pipFocusVisibilityTimer = new()
    {
        Interval = TimeSpan.FromMilliseconds(100)
    };

    private readonly HashSet<string> _pipFocusAutoHiddenPipKeys = new(StringComparer.Ordinal);
    private CheckBox? _pipFocusVisibilityCheck;
    private bool _pipResolutionCurrentlyAutoHidden;
    private (int Width, int Height)? _lastPipVisibilityResolution;
    private (int Width, int Height)? _lastNativeVisibilityResolution;
    private bool _lastVisibilityOption;
    private bool _pipFocusVisibilityInitialized;
    private bool _pipFocusVisibilityEnabled;
    private bool _pipFocusCurrentlyAutoHidden;
    private bool _pipFocusAutoHidBurstMonitor;
    private bool _pipFocusAutoHidFilterKeysPill;
    private bool _pipFocusAutoHidPipVisibilityPill;

    private static string PipFocusVisibilityPreferencePath =>
        Path.Combine(SettingsService.AppDir, "pip-focus-visibility.txt");

    protected override void OnContentRendered(EventArgs e)
    {
        base.OnContentRendered(e);
        InitializePipFocusVisibilityFeature();
    }

    private void InitializePipFocusVisibilityFeature()
    {
        if (_pipFocusVisibilityInitialized) return;
        _pipFocusVisibilityInitialized = true;

        _pipFocusVisibilityEnabled = LoadPipFocusVisibilityPreference();
        InitializePipResolutionVisibilityOption();
        AddPipFocusVisibilityOptionToUi();

        _pipFocusVisibilityTimer.Tick += PipFocusVisibilityTimer_Tick;
        _pipFocusVisibilityTimer.Start();
        Closed += (_, _) => _pipFocusVisibilityTimer.Stop();

        ApplyPipFocusVisibilityState();
    }

    private void AddPipFocusVisibilityOptionToUi()
    {
        if (_pipFocusVisibilityCheck != null) return;
        if (TopMostCheck?.Parent is not Panel optionPanel) return;

        _pipFocusVisibilityCheck = new CheckBox
        {
            Content = "메이플 활성 시만 PIP 표시",
            IsChecked = _pipFocusVisibilityEnabled,
            Style = FindResource("OptionCheck") as Style,
            ToolTip = "메이플스토리 또는 Maple PiP Manager가 활성화되어 있을 때만 PIP를 표시합니다.\n" +
                      "Chrome/Discord 등 다른 프로그램으로 전환하면 자동으로 숨깁니다.\n" +
                      "'항상 위' 옵션과 함께 사용하면 메이플에서는 위에 표시되고 다른 앱에서는 보이지 않습니다."
        };

        _pipFocusVisibilityCheck.Checked += PipFocusVisibilityCheck_Changed;
        _pipFocusVisibilityCheck.Unchecked += PipFocusVisibilityCheck_Changed;
        optionPanel.Children.Add(_pipFocusVisibilityCheck);
    }

    private void InitializePipResolutionVisibilityOption()
    {
        PipResolutionVisibilityCheck.IsChecked = _settings.PipHideOnResolutionMismatch;
        PipResolutionVisibilityCheck.Checked += (_, _) => SetPipResolutionVisibilityEnabled(true);
        PipResolutionVisibilityCheck.Unchecked += (_, _) => SetPipResolutionVisibilityEnabled(false);
    }

    private void PipFocusVisibilityCheck_Changed(object sender, RoutedEventArgs e)
    {
        _pipFocusVisibilityEnabled = _pipFocusVisibilityCheck?.IsChecked == true;
        SavePipFocusVisibilityPreference(_pipFocusVisibilityEnabled);

        if (_pipFocusVisibilityEnabled)
        {
            ApplyPipFocusVisibilityState();
            if (StatusText != null) StatusText.Text = "메이플 활성 시만 PIP 표시: ON";
        }
        else
        {
            ApplyPipFocusVisibilityState();
            if (StatusText != null) StatusText.Text = "메이플 활성 시만 PIP 표시: OFF";
        }

        SettingsService.Log($"pip_focus_visibility | enabled={_pipFocusVisibilityEnabled}");
    }

    private void PipFocusVisibilityTimer_Tick(object? sender, EventArgs e)
    {
        ApplyPipFocusVisibilityState();
    }

    private void SetPipResolutionVisibilityEnabled(bool enabled)
    {
        _settings.PipHideOnResolutionMismatch = enabled;
        SaveSettings();
        ApplyPipFocusVisibilityState();
        UpdateResolutionMatchUi();
        UpdatePipVisibilityPillState();
        UpdateFilterKeysRuntime(applyWhenNeeded: true);
        if (StatusText != null)
            StatusText.Text = IsPipResolutionMismatch()
                ? "해상도 불일치 · PIP 자동 숨김 적용"
                : enabled ? "해상도 불일치 시 PIP 숨김: ON" : "해상도 불일치 시 PIP 숨김: OFF";
        SettingsService.Log($"pip_resolution_visibility | enabled={enabled}");
    }

    private bool IsPipResolutionMismatch()
    {
        if (!_settings.PipHideOnResolutionMismatch) return false;
        var current = GetCurrentTargetResolution();
        var preset = _settings.Presets.ElementAtOrDefault(Math.Clamp(_settings.ActivePresetIndex, 0, PresetSlotCount - 1));
        var saved = GetSavedPresetResolution(preset);
        // Use exactly the same WGC resolution pair as the mismatch badge.
        // FilterKeys connection validation is independent and must not veto hiding PiPs.
        return current is not null && saved is not null &&
            (!ResolutionEquals(current,saved) || IsNativeResolutionMismatch(current,saved));
    }

    private (int Width,int Height)? TryGetNativeTargetSize()
    {
        if (_target == null || !HasFilterKeysTargetConnection() || NativeMethods.IsIconic(_target.Hwnd)) return null;
        if (NativeMethods.GetClientRect(_target.Hwnd,out var rect) && rect.Width > 0 && rect.Height > 0)
            return (rect.Width,rect.Height);
        return null;
    }

    // WGC baseline is not a client rectangle; tolerate titlebar and borders.
    private bool IsNativeResolutionMismatch((int Width,int Height)? current,(int Width,int Height)? saved)
    {
        if (current is null || saved is null || _target == null || !ResolutionEquals(current,saved)) return false;
        var client = TryGetNativeTargetSize();
        if (client is null || !NativeMethods.GetWindowRect(_target.Hwnd,out var outer) || outer.Width <= 0 || outer.Height <= 0) return false;
        var baseline = saved.Value;
        const int tolerance = 64;
        return (Math.Abs(client.Value.Width-baseline.Width)>tolerance && Math.Abs(outer.Width-baseline.Width)>tolerance)
            || (Math.Abs(client.Value.Height-baseline.Height)>tolerance && Math.Abs(outer.Height-baseline.Height)>tolerance);
    }

    private void ApplyPipFocusVisibilityState()
    {
        var current = GetCurrentTargetResolution();
        var native = TryGetNativeTargetSize();
        if (_lastPipVisibilityResolution != current || _lastNativeVisibilityResolution != native || _lastVisibilityOption != _settings.PipHideOnResolutionMismatch)
        {
            _lastPipVisibilityResolution = current;
            _lastNativeVisibilityResolution = native;
            _lastVisibilityOption = _settings.PipHideOnResolutionMismatch;
            UpdateResolutionMatchUi();
        }

        var resolutionMismatch = IsPipResolutionMismatch();
        var focusAllowed = !_pipFocusVisibilityEnabled || IsPipFocusVisibilityContextAllowed();
        if (resolutionMismatch || !focusAllowed)
            HidePipsForFocusRule();
        else
            RestorePipsHiddenByFocusRule();

        // Resolution blocking affects combat PiPs, not their control pills.
        if (!focusAllowed)
            HideControlPillsForFocusRule();
        else
            RestoreControlPillsHiddenByFocusRule();

        if (_pipResolutionCurrentlyAutoHidden != resolutionMismatch)
        {
            _pipResolutionCurrentlyAutoHidden = resolutionMismatch;
            UpdatePipVisibilityPillState();
            UpdateFilterKeysRuntime(applyWhenNeeded: true);
            SettingsService.Log($"pip_resolution_auto_hidden | hidden={resolutionMismatch} | current={FormatResolution(current)} | native={FormatResolution(native)} | option={_settings.PipHideOnResolutionMismatch} | fk_link={_settings.PipHideTurnsOffFilterKeys}");
        }
    }

    private bool IsPipFocusVisibilityContextAllowed()
    {
        var foreground = NativeMethods.GetForegroundWindow();
        if (foreground == IntPtr.Zero) return false;

        NativeMethods.GetWindowThreadProcessId(foreground, out var foregroundPid);

        // Keep PiPs visible while the user edits the manager or directly interacts with a PiP.
        if (foregroundPid == (uint)Environment.ProcessId) return true;

        // Use the selected target process only. Do not fall back to window-title matching here:
        // a browser tab containing words such as "메이플" must not accidentally keep PiPs visible.
        if (_target == null || _target.ProcessId <= 0) return false;
        return foregroundPid == (uint)_target.ProcessId;
    }

    private bool IsPipFocusVisibilityDisplayAllowedNow()
    {
        return !IsPipResolutionMismatch() && (!_pipFocusVisibilityEnabled || IsPipFocusVisibilityContextAllowed());
    }

    private void HidePipsForFocusRule()
    {
        // Inspect new/recreated overlays as well as those present at the transition.
        if (!_pipFocusCurrentlyAutoHidden)
            _pipFocusAutoHiddenPipKeys.Clear();
        _pipFocusCurrentlyAutoHidden = true;
        foreach (var overlay in GetAllOverlays().ToList())
        {
            if (!overlay.IsVisible) continue;
            if (!_allPipsTemporarilyHidden)
                _pipFocusAutoHiddenPipKeys.Add(GetPipKey(overlay));
            overlay.Hide();
        }

        if (_burstMonitorWindow?.IsVisible == true)
        {
            if (!_allPipsTemporarilyHidden) _pipFocusAutoHidBurstMonitor = true;
            _burstMonitorWindow.Hide();
        }
    }

    private void HideControlPillsForFocusRule()
    {
        if (_filterKeysPillWindow?.IsVisible == true)
        {
            _pipFocusAutoHidFilterKeysPill = true;
            _filterKeysPillWindow!.Hide();
        }

        if (_pipVisibilityPillWindow?.IsVisible == true)
        {
            _pipFocusAutoHidPipVisibilityPill = true;
            _pipVisibilityPillWindow!.Hide();
        }
    }

    private void RestorePipsHiddenByFocusRule()
    {
        if (!_pipFocusCurrentlyAutoHidden &&
            _pipFocusAutoHiddenPipKeys.Count == 0 &&
            !_pipFocusAutoHidBurstMonitor)
        {
            return;
        }

        foreach (var key in _pipFocusAutoHiddenPipKeys.ToList())
        {
            var overlay = GetOverlayByPipKey(key);
            if (_allPipsTemporarilyHidden || overlay == null || overlay.IsVisible) continue;

            try
            {
                overlay.Show();
                overlay.Topmost = _settings.TopMost;
            }
            catch (InvalidOperationException)
            {
                // The PiP may have been permanently closed/recreated while hidden.
                // In that case its current runtime state takes precedence.
            }
        }
        _pipFocusAutoHiddenPipKeys.Clear();

        if (_pipFocusAutoHidBurstMonitor)
        {
            if (_burstMonitorWindow == null && _settings.BurstMonitorVisible && !_allPipsTemporarilyHidden)
            {
                UpdateBurstMonitorVisibility();
            }

            if (_burstMonitorWindow != null &&
                _settings.BurstMonitorVisible &&
                !_allPipsTemporarilyHidden &&
                !_burstMonitorWindow.IsVisible)
            {
                try
                {
                    _burstMonitorWindow.Show();
                    _burstMonitorWindow.ForceTopMost();
                }
                catch (InvalidOperationException)
                {
                }
            }
        }
        _pipFocusAutoHidBurstMonitor = false;
        _pipFocusCurrentlyAutoHidden = false;
    }

    private void RestoreControlPillsHiddenByFocusRule()
    {
        if (_pipFocusAutoHidFilterKeysPill)
        {
            if (_filterKeysPillWindow == null && _settings.FilterKeysPillVisible)
            {
                UpdateFilterKeysPillVisibility();
            }

            if (_filterKeysPillWindow != null &&
                _settings.FilterKeysPillVisible &&
                !_filterKeysPillWindow.IsVisible)
            {
                try
                {
                    _filterKeysPillWindow.Show();
                    _filterKeysPillWindow.ForceTopMost();
                }
                catch (InvalidOperationException)
                {
                }
            }
        }
        _pipFocusAutoHidFilterKeysPill = false;

        if (_pipFocusAutoHidPipVisibilityPill)
        {
            if (_pipVisibilityPillWindow == null && _settings.PipVisibilityPillVisible)
            {
                UpdatePipVisibilityPillVisibility();
            }

            if (_pipVisibilityPillWindow != null &&
                _settings.PipVisibilityPillVisible &&
                !_pipVisibilityPillWindow.IsVisible)
            {
                try
                {
                    _pipVisibilityPillWindow.Show();
                    _pipVisibilityPillWindow.SetPipsHidden(_allPipsTemporarilyHidden || IsPipResolutionMismatch());
                    if (_settings.PipPositionLockedToTarget)
                    {
                        ApplyPipVisibilityPillTargetLockedPosition();
                    }
                    _pipVisibilityPillWindow.ForceTopMost();
                }
                catch (InvalidOperationException)
                {
                }
            }
        }
        _pipFocusAutoHidPipVisibilityPill = false;
    }

    private void ShowCombatOverlayIfAllowed(OverlayWindow overlay)
    {
        if (_allPipsTemporarilyHidden) return;
        if (!IsPipFocusVisibilityDisplayAllowedNow())
        {
            // Remember desired visibility even when a new preset creates PiPs while blocked.
            if (!_pipFocusCurrentlyAutoHidden)
                _pipFocusAutoHiddenPipKeys.Clear();
            _pipFocusCurrentlyAutoHidden = true;
            _pipFocusAutoHiddenPipKeys.Add(GetPipKey(overlay));
            if (overlay.IsVisible) overlay.Hide();
            return;
        }
        if (!overlay.IsVisible) overlay.Show();
    }

    private bool TrySuppressFilterKeysForResolutionMismatch()
    {
        if (!_settings.PipHideTurnsOffFilterKeys || !IsPipResolutionMismatch()) return false;
        if (_filterKeysAppliedByThisApp) TryTurnOffFilterKeys("해상도 불일치 PIP 숨김 연동");
        if (!_filterKeysAppliedByThisApp)
            SetFilterKeysVisualState("OFF", "필터키 OFF · 해상도 불일치 PIP 숨김", FilterKeysVisualKind.Off);
        return true;
    }

    private static bool LoadPipFocusVisibilityPreference()
    {
        try
        {
            if (!File.Exists(PipFocusVisibilityPreferencePath)) return false;
            var text = File.ReadAllText(PipFocusVisibilityPreferencePath).Trim();
            if (text == "1") return true;
            if (text == "0") return false;
            return bool.TryParse(text, out var enabled) && enabled;
        }
        catch
        {
            return false;
        }
    }

    private static void SavePipFocusVisibilityPreference(bool enabled)
    {
        try
        {
            Directory.CreateDirectory(SettingsService.AppDir);
            File.WriteAllText(PipFocusVisibilityPreferencePath, enabled ? "1" : "0");
        }
        catch
        {
            // Keep the viewer non-blocking if AppData is temporarily unavailable.
        }
    }
}
