using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using EyeUnlock.Core;
using EyeUnlock.Core.Auth;
using EyeUnlock.Core.Ipc;
using EyeUnlock.Core.Presence;
using EyeUnlock.Core.Vision;
using EyeUnlock.Ui;
using Microsoft.Win32;

namespace EyeUnlock.Tray;

/// <summary>
/// Notification-area app that locks the PC when you walk away. It only turns the camera on after the keyboard
/// and mouse have been idle for a while, so it stays out of the way (and out of video calls) while you work.
/// When the PC is locked, the "Eye unlock" option on the lock screen signs you back in.
/// </summary>
internal sealed class TrayContext : ApplicationContext
{
    private readonly NotifyIcon _icon = new();
    private readonly ToolStripMenuItem _enabledItem = new("Lock when I walk away") { CheckOnClick = true };
    private readonly ToolStripMenuItem _pauseItem = new("Pause for 1 hour");
    private readonly ToolStripMenuItem _statusItem = new("Starting...") { Enabled = false };
    private readonly ServiceClient _client = ServiceClient.User();
    private readonly SynchronizationContext _ui;
    private readonly CancellationTokenSource _stop = new();
    private EyeUnlockSettings _settings = new();
    private volatile bool _sessionLocked;
    private volatile bool _enrolled;
    private DateTime _pausedUntil = DateTime.MinValue;
    private CountdownForm? _countdown;
    private readonly Icon _normal = UiHelpers.EyeIcon(32), _watching = UiHelpers.EyeIcon(32, Color.FromArgb(230, 140, 0)), _off = UiHelpers.EyeIcon(32, Color.Gray);

    public TrayContext()
    {
        _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        var menu = new ContextMenuStrip();
        menu.Items.Add(_statusItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_enabledItem);
        menu.Items.Add(_pauseItem);
        menu.Items.Add("Lock now", null, (_, _) => LockWorkStation());
        menu.Items.Add("Open Eye Unlock Setup", null, (_, _) => OpenSetup());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => ExitThread());
        _icon.ContextMenuStrip = menu;
        _icon.Icon = _off;
        _icon.Text = "Eye Unlock";
        _icon.Visible = true;
        _icon.DoubleClick += (_, _) => OpenSetup();
        _enabledItem.Checked = true;
        _pauseItem.Click += (_, _) =>
        {
            _pausedUntil = _pausedUntil > DateTime.Now ? DateTime.MinValue : DateTime.Now.AddHours(1);
            _pauseItem.Checked = _pausedUntil > DateTime.Now;
        };
        SystemEvents.SessionSwitch += OnSessionSwitch;
        Task.Run(() => MonitorLoop(_stop.Token));
    }

    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.ConsoleDisconnect or SessionSwitchReason.RemoteDisconnect)
            _sessionLocked = true;
        else if (e.Reason is SessionSwitchReason.SessionUnlock or SessionSwitchReason.ConsoleConnect or SessionSwitchReason.SessionLogon)
            _sessionLocked = false;
    }

    private void Ui(Action a) => _ui.Post(_ => { try { a(); } catch { } }, null);

    private void SetStatus(string text, Icon icon)
    {
        Ui(() =>
        {
            _statusItem.Text = text;
            _icon.Text = ("Eye Unlock: " + text).Length > 63 ? ("Eye Unlock: " + text)[..63] : "Eye Unlock: " + text;
            _icon.Icon = icon;
        });
    }

    private async Task RefreshFromServiceAsync()
    {
        var st = await _client.SendAsync(new PipeRequest { Op = Ops.Status }, 5000);
        _enrolled = st.Ok && st.Status?.Enrolled == true;
        if (_enrolled)
        {
            var s = await _client.SendAsync(new PipeRequest { Op = Ops.GetSettings }, 5000);
            if (s.Ok && s.Settings != null) _settings = s.Settings;
        }
    }

    private async Task MonitorLoop(CancellationToken ct)
    {
        FaceEngine? engine = null;
        IFrameSource? camera = null;
        PresenceMonitor? monitor = null;
        (int, int, int) monitorKey = default;
        var clock = Stopwatch.StartNew();
        DateTime nextRefresh = DateTime.MinValue, nextCameraTry = DateTime.MinValue;

        void CloseCamera() { camera?.Dispose(); camera = null; }

        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(_settings.WalkAwayCheckIntervalMs, ct);

                if (DateTime.Now >= nextRefresh)
                {
                    await RefreshFromServiceAsync();
                    nextRefresh = DateTime.Now.AddMinutes(1);
                    var key = (_settings.WalkAwaySeconds, _settings.WalkAwayWarningSeconds, _settings.WalkAwayIgnoreIfActiveSeconds);
                    if (monitor == null || key != monitorKey) { monitor = new PresenceMonitor(_settings); monitorKey = key; }
                }

                bool wanted = _enrolled && _settings.WalkAwayLockEnabled && _enabledItem.Checked && DateTime.Now >= _pausedUntil;
                if (!_enrolled) { CloseCamera(); HideCountdown(); SetStatus("not set up for this account", _off); continue; }
                if (!wanted) { CloseCamera(); HideCountdown(); SetStatus(DateTime.Now < _pausedUntil ? "paused" : "walk-away lock off", _off); continue; }
                if (_sessionLocked) { CloseCamera(); HideCountdown(); monitor?.Reset(); SetStatus("PC locked", _normal); continue; }

                double idle = IdleSeconds();
                if (idle < _settings.WalkAwayIgnoreIfActiveSeconds)
                {
                    // You're using the PC: no camera needed.
                    CloseCamera();
                    HideCountdown();
                    monitor!.Update(clock.Elapsed.TotalSeconds, PresenceState.Present, idle);
                    SetStatus("watching for you to walk away", _normal);
                    continue;
                }

                PresenceState state;
                if (camera == null && DateTime.Now >= nextCameraTry)
                {
                    try
                    {
                        engine ??= new FaceEngine(ModelFiles.Locate());
                        camera = CameraFrameSource.Open(_settings.CameraIndex);
                    }
                    catch { nextCameraTry = DateTime.Now.AddSeconds(15); }
                }
                if (camera == null || engine == null) state = PresenceState.Unknown;
                else
                {
                    using var frame = camera.Read();
                    if (frame == null) { state = PresenceState.Unknown; CloseCamera(); nextCameraTry = DateTime.Now.AddSeconds(5); }
                    else
                    {
                        var a = engine.Analyze(frame);
                        camera.Report(a != null);
                        if (a == null) state = a == null && Cv2Mean(frame) < 30 ? PresenceState.Unknown : PresenceState.Away;
                        else
                        {
                            var r = await _client.SendAsync(new PipeRequest { Op = Ops.VerifyPresence, Probe = a.ToProbe(), EmbedderId = engine.EmbedderId }, 5000);
                            state = !r.Ok ? PresenceState.Unknown : r.IsMatch == true ? PresenceState.Present : PresenceState.Away;
                        }
                    }
                }

                var d = monitor!.Update(clock.Elapsed.TotalSeconds, state, idle);
                switch (d.Action)
                {
                    case PresenceAction.Warn:
                        SetStatus($"locking in {d.SecondsLeft} s", _watching);
                        ShowCountdown(d.SecondsLeft);
                        break;
                    case PresenceAction.Lock:
                        HideCountdown();
                        CloseCamera();
                        _sessionLocked = true;
                        LockWorkStation();
                        break;
                    case PresenceAction.Paused:
                        HideCountdown();
                        SetStatus(state == PresenceState.Unknown ? "camera unavailable or too dark" : "PC locked", _off);
                        break;
                    default:
                        HideCountdown();
                        SetStatus(state == PresenceState.Present ? "you're here" : "no one in view", state == PresenceState.Present ? _normal : _watching);
                        break;
                }
            }
        }
        catch (OperationCanceledException) { }
        finally { CloseCamera(); engine?.Dispose(); }
    }

    private static double Cv2Mean(OpenCvSharp.Mat m) => OpenCvSharp.Cv2.Mean(m).Val0;

    private void ShowCountdown(int seconds) => Ui(() =>
    {
        _countdown ??= new CountdownForm();
        _countdown.SetSeconds(seconds);
        if (!_countdown.Visible) _countdown.Show();
    });

    private void HideCountdown() => Ui(() => { if (_countdown is { Visible: true }) _countdown.Hide(); });

    private static void OpenSetup()
    {
        var exe = Path.Combine(AppContext.BaseDirectory, "EyeUnlock.Setup.exe");
        try { Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, Verb = "runas" }); }
        catch { /* cancelled at the administrator prompt */ }
    }

    protected override void ExitThreadCore()
    {
        _stop.Cancel();
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        _icon.Visible = false;
        _icon.Dispose();
        _countdown?.Dispose();
        _client.Dispose();
        base.ExitThreadCore();
    }

    // ---- Win32 ----
    [StructLayout(LayoutKind.Sequential)]
    private struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool LockWorkStation();

    private static double IdleSeconds()
    {
        var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        if (!GetLastInputInfo(ref info)) return 0;
        return unchecked((uint)Environment.TickCount - info.dwTime) / 1000.0;
    }
}

/// <summary>A small always-on-top notice in the corner: "Locking in 5 s. Move the mouse to stay signed in."</summary>
internal sealed class CountdownForm : Form
{
    private readonly Label _label = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, Font = new Font("Segoe UI Semibold", 12f), ForeColor = Color.White };

    public CountdownForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.FromArgb(32, 32, 32);
        Size = new Size(360, 80);
        Controls.Add(_label);
        var area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 720);
        Location = new Point(area.Right - Width - 16, area.Bottom - Height - 16);
    }

    protected override bool ShowWithoutActivation => true;

    public void SetSeconds(int s) => _label.Text = $"Locking in {s} s\nMove the mouse to stay signed in";
}
