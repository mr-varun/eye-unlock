using System;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using EyeUnlock.Core;
using EyeUnlock.Core.Enrollment;
using EyeUnlock.Core.Ipc;
using EyeUnlock.Core.Liveness;
using EyeUnlock.Core.Matching;
using EyeUnlock.Core.Vision;
using EyeUnlock.Ui;
using Microsoft.Win32;

namespace EyeUnlock.Setup;

internal sealed class SetupForm : Form
{
    private enum Mode { Idle, Enrol, Blink, Test }

    private readonly ServiceClient _client = ServiceClient.Admin();
    private FaceEngine? _engine;
    private CameraWorker? _camera;
    private Mode _mode = Mode.Idle;
    private bool _uiBusy;
    private EyeUnlockSettings _settings = new();

    // enrolment
    private EnrollmentSession? _session;
    private BlinkCalibration? _blink;
    private double _blinkUntil;
    private FaceTemplate? _lastTemplate;

    // test
    private LivenessDetector? _liveness;
    private bool _queryInFlight;
    private double _lastQuery;

    // controls
    private readonly PictureBox _preview = new() { Width = 640, Height = 480, SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.Black };
    private readonly Label _serviceStatus = new() { AutoSize = false, Height = 44, Dock = DockStyle.Top, Padding = new Padding(8), Font = new Font("Segoe UI", 9.5f) };
    private readonly TabControl _tabs = new() { Dock = DockStyle.Fill };
    private readonly Label _enrolInstruction = Big("Press Start, then follow the prompts.");
    private readonly ProgressBar _enrolProgress = new() { Width = 360, Height = 18, Maximum = 100 };
    private readonly Button _enrolStart = new() { Text = "Start", Width = 120, Height = 34 };
    private readonly Label _enrolDetail = Small("");
    private readonly Label _testResult = Big("Press Start test after saving your face.");
    private readonly Label _testDetail = Small("");
    private readonly Button _testStart = new() { Text = "Start test", Width = 120, Height = 34 };
    private readonly TextBox _user = new() { Width = 300 };
    private readonly TextBox _domain = new() { Width = 300 };
    private readonly TextBox _password = new() { Width = 300, UseSystemPasswordChar = true };
    private readonly Button _savePassword = new() { Text = "Check and save", Width = 140, Height = 32 };
    private readonly Label _passwordResult = Small("");
    private readonly ComboBox _cameraIndex = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 230 };
    private readonly NumericUpDown _timeout = new() { Minimum = 5, Maximum = 60, Width = 60 };
    private readonly ComboBox _livenessMode = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 300 };
    private readonly TrackBar _strictness = new() { Minimum = 60, Maximum = 140, TickFrequency = 10, Width = 300 };
    private readonly Label _strictnessLabel = Small("");
    private readonly CheckBox _walkAway = new() { Text = "Lock the PC when I walk away (tray app)", AutoSize = true };
    private readonly NumericUpDown _walkAwaySeconds = new() { Minimum = 5, Maximum = 600, Width = 70 };
    private readonly Button _saveSettings = new() { Text = "Save settings", Width = 140, Height = 32 };
    private readonly Label _settingsResult = Small("");

    public SetupForm()
    {
        Text = "Eye Unlock Setup";
        Icon = UiHelpers.EyeIcon(32);
        Font = new Font("Segoe UI", 9.5f);
        ClientSize = new Size(1180, 600);
        MinimumSize = new Size(1000, 560);
        StartPosition = FormStartPosition.CenterScreen;

        var left = new Panel { Dock = DockStyle.Left, Width = 660, Padding = new Padding(10) };
        _preview.Dock = DockStyle.Fill;
        left.Controls.Add(_preview);
        var right = new Panel { Dock = DockStyle.Fill, Padding = new Padding(6) };
        right.Controls.Add(_tabs);
        Controls.Add(right);
        Controls.Add(left);
        Controls.Add(_serviceStatus);

        _tabs.TabPages.Add(BuildEnrolTab());
        _tabs.TabPages.Add(BuildTestTab());
        _tabs.TabPages.Add(BuildPasswordTab());
        _tabs.TabPages.Add(BuildSettingsTab());

        Load += async (_, _) => await OnLoadAsync();
        FormClosing += (_, _) => { _camera?.Dispose(); _engine?.Dispose(); _client.Dispose(); };
    }

    private static Label Big(string t) => new() { Text = t, AutoSize = false, Width = 470, Height = 64, Font = new Font("Segoe UI Semibold", 13f) };
    private static Label Small(string t) => new() { Text = t, AutoSize = false, Width = 470, Height = 80, ForeColor = Color.DimGray };

    private static FlowLayoutPanel Flow() => new() { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(12), AutoScroll = true };

    private TabPage BuildEnrolTab()
    {
        var p = Flow();
        p.Controls.Add(Small("Sit about an arm's length from the camera with light on your face. You'll be asked to turn " +
                             "your head a little in a few directions, then to blink. Only numbers describing your face are kept, never photos."));
        p.Controls.Add(_enrolInstruction);
        p.Controls.Add(_enrolProgress);
        p.Controls.Add(_enrolStart);
        p.Controls.Add(_enrolDetail);
        _enrolStart.Click += (_, _) => StartEnrolment();
        return new TabPage("1. Enrol face") { Controls = { p } };
    }

    private TabPage BuildTestTab()
    {
        var p = Flow();
        p.Controls.Add(Small("Checks the camera against the face saved in the service, the same way the sign-in screen does. " +
                             "Try it in your usual lighting, with and without glasses, and ask someone else to try too."));
        p.Controls.Add(_testResult);
        p.Controls.Add(_testStart);
        p.Controls.Add(_testDetail);
        _testStart.Click += (_, _) => ToggleTest();
        return new TabPage("2. Test") { Controls = { p } };
    }

    private TabPage BuildPasswordTab()
    {
        var p = Flow();
        p.Controls.Add(Small("The sign-in screen still needs your Windows password behind the scenes. It's checked with Windows, " +
                             "then encrypted so only the Eye Unlock service (running as SYSTEM) can read it. If you change your password, enter it here again."));
        p.Controls.Add(new Label { Text = "User name (for a Microsoft account, your email address)", AutoSize = true });
        p.Controls.Add(_user);
        p.Controls.Add(new Label { Text = "Domain (this PC's name for a local account, MicrosoftAccount for a Microsoft account)", AutoSize = true, MaximumSize = new Size(470, 0) });
        p.Controls.Add(_domain);
        p.Controls.Add(new Label { Text = "Windows password (not your PIN)", AutoSize = true });
        p.Controls.Add(_password);
        p.Controls.Add(_savePassword);
        p.Controls.Add(_passwordResult);
        _savePassword.Click += async (_, _) => await SavePasswordAsync();
        FillAccountGuess();
        return new TabPage("3. Windows password") { Controls = { p } };
    }

    private TabPage BuildSettingsTab()
    {
        var p = Flow();
        _livenessMode.Items.AddRange(new object[] { "Blink (recommended)", "Blink or head turn", "Off: a photo could unlock (not recommended)" });
        _cameraIndex.Items.Add("Automatic (any connected camera)"); // item n is camera n - 1; AnyCamera is -1
        for (int i = 0; i <= 9; i++) _cameraIndex.Items.Add($"Only camera {i}");
        _cameraIndex.SelectedIndex = 0;
        p.Controls.Add(Row("Camera", _cameraIndex));
        p.Controls.Add(Row("Seconds to look for you at sign-in", _timeout));
        p.Controls.Add(new Label { Text = "Live-person check", AutoSize = true });
        p.Controls.Add(_livenessMode);
        p.Controls.Add(new Label { Text = "Strictness (left = stricter, may ask you to retry more; right = looser, easier for look-alikes)", AutoSize = true, MaximumSize = new Size(470, 0) });
        p.Controls.Add(_strictness);
        p.Controls.Add(_strictnessLabel);
        p.Controls.Add(_walkAway);
        p.Controls.Add(Row("Lock after this many seconds away", _walkAwaySeconds));
        p.Controls.Add(_saveSettings);
        p.Controls.Add(_settingsResult);
        var reset = new Button { Text = "Resume after too many failed tries", Width = 260, Height = 30 };
        reset.Click += async (_, _) => { var r = await _client.SendAsync(new PipeRequest { Op = Ops.ResetLockout }); _settingsResult.Text = r.Ok ? "Eye unlock resumed." : r.Error; await RefreshStatusAsync(); };
        p.Controls.Add(reset);
        var remove = new Button { Text = "Remove my face and saved password", Width = 260, Height = 30, ForeColor = Color.DarkRed };
        remove.Click += async (_, _) => await RemoveAllAsync();
        p.Controls.Add(remove);
        _strictness.ValueChanged += (_, _) => _strictnessLabel.Text = $"{_strictness.Value / 100f:0.00}x the normal limit";
        _saveSettings.Click += async (_, _) => await SaveSettingsAsync();
        return new TabPage("4. Settings") { Controls = { p } };
    }

    private static Control Row(string label, Control c)
    {
        var f = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = new Padding(0, 4, 0, 4) };
        f.Controls.Add(new Label { Text = label, AutoSize = true, Margin = new Padding(0, 6, 8, 0) });
        f.Controls.Add(c);
        return f;
    }

    // ---------------- start-up ----------------

    private async Task OnLoadAsync()
    {
        _serviceStatus.Text = "Loading face models...";
        await RefreshStatusAsync();
        var s = await _client.SendAsync(new PipeRequest { Op = Ops.GetSettings });
        if (s.Ok && s.Settings != null) { _settings = s.Settings; ShowSettings(); }
        try
        {
            _engine = await Task.Run(() => new FaceEngine(ModelFiles.Locate()));
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "The face models couldn't be loaded: " + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        _camera = new CameraWorker(_engine);
        _camera.Frame += OnFrame;
        _camera.Failed += msg => BeginInvoke(() => _serviceStatus.Text = "Camera problem: " + msg);
        _camera.Start(_settings.CameraIndex);
        await RefreshStatusAsync();
    }

    private async Task RefreshStatusAsync()
    {
        var r = await _client.SendAsync(new PipeRequest { Op = Ops.Status });
        if (!r.Ok || r.Status == null) { _serviceStatus.Text = r.Error ?? "Service unavailable"; _serviceStatus.ForeColor = Color.DarkRed; return; }
        var st = r.Status;
        string face = st.Enrolled ? $"Face saved ({st.EnrolledUtc?.ToLocalTime():d}, model {st.EmbedderId})" : "No face saved yet";
        string pw = !st.CredentialSaved ? "no password saved" : st.CredentialNeedsUpdate ? "PASSWORD NEEDS UPDATING" : $"password saved for {st.Domain}\\{st.UserName}";
        string model = _engine == null ? "" : _engine.EmbedderId == EmbedderIds.OpenFace
            ? "  Using the basic OpenFace model; see README to add the stronger SFace model."
            : "  Using the SFace model.";
        _serviceStatus.Text = $"{face}; {pw}.{(st.LockedOut ? "  Paused after failed tries." : "")}{model}";
        _serviceStatus.ForeColor = st.Enrolled && st.CredentialSaved && !st.CredentialNeedsUpdate ? Color.DarkGreen : Color.DarkOrange;
    }

    private void FillAccountGuess()
    {
        _user.Text = Environment.UserName;
        _domain.Text = Environment.UserDomainName;
        try
        {
            // A Microsoft account keeps its email address under IdentityCRL.
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\IdentityCRL\UserExtendedProperties");
            var email = k?.GetSubKeyNames().FirstOrDefault(n => n.Contains('@'));
            if (email != null) { _user.Text = email; _domain.Text = "MicrosoftAccount"; }
        }
        catch { }
    }

    // ---------------- frames ----------------

    private void OnFrame(Bitmap bmp, FaceAnalysis? a, double t)
    {
        if (_uiBusy || IsDisposed) { bmp.Dispose(); return; }
        _uiBusy = true;
        try
        {
            BeginInvoke(() =>
            {
                try { HandleFrame(bmp, a, t); }
                finally { _uiBusy = false; }
            });
        }
        catch { _uiBusy = false; bmp.Dispose(); }
    }

    private void HandleFrame(Bitmap bmp, FaceAnalysis? a, double t)
    {
        var color = Color.Gold;
        switch (_mode)
        {
            case Mode.Enrol when _session != null:
            {
                var v = _session.Feed(a, t);
                if (v == FrameVerdict.Accepted || v == FrameVerdict.Done) color = Color.LimeGreen;
                _enrolInstruction.Text = _session.IsComplete ? "Great. Now blink slowly 3 times." :
                    v is FrameVerdict.WrongPose or FrameVerdict.TooSoon or FrameVerdict.Accepted ? _session.CurrentStep!.Instruction : _session.Describe(v);
                _enrolProgress.Value = (int)(_session.Progress * 90);
                _enrolDetail.Text = $"{_session.TotalSamples} of {_session.TotalNeeded} samples" +
                                    (a != null ? $"   turn {a.Yaw:+0.00;-0.00}  tilt {a.Pitch:0.00}  eyes {a.EyeAspectRatio:0.00}" : "");
                if (_session.IsComplete) { _mode = Mode.Blink; _blink = new BlinkCalibration(); _blinkUntil = t + 5; }
                break;
            }
            case Mode.Blink when _blink != null:
                _blink.Feed(a);
                _enrolProgress.Value = Math.Min(100, 90 + (int)(10 * (1 - (_blinkUntil - t) / 5)));
                if (t >= _blinkUntil) { _mode = Mode.Idle; _ = FinishEnrolmentAsync(); }
                break;
            case Mode.Test:
                color = TestFrame(a, t);
                break;
        }
        UiHelpers.DrawOverlay(bmp, a, mirror: true, color);
        var old = _preview.Image;
        _preview.Image = bmp;
        old?.Dispose();
    }

    // ---------------- enrolment ----------------

    private void StartEnrolment()
    {
        if (_engine == null || _camera == null) return;
        _mode = Mode.Idle;
        _session = new EnrollmentSession(_engine.EmbedderId);
        _enrolProgress.Value = 0;
        _enrolInstruction.Text = _session.CurrentStep!.Instruction;
        _enrolStart.Text = "Start again";
        _mode = Mode.Enrol;
    }

    private async Task FinishEnrolmentAsync()
    {
        if (_session == null || _blink == null) return;
        var (open, closed, blinked) = _blink.Result();
        _lastTemplate = _session.BuildTemplate(open, blinked ? closed : 0);
        _enrolInstruction.Text = "Saving...";
        var r = await _client.SendAsync(new PipeRequest { Op = Ops.SaveTemplate, TemplateJson = _lastTemplate.ToJson() });
        _enrolProgress.Value = 100;
        if (!r.Ok) { _enrolInstruction.Text = "Couldn't save: " + r.Error; return; }
        _enrolInstruction.Text = "Face saved. Now try the Test tab.";
        var notes = $"Consistency {_lastTemplate.SelfDistance:0.00} (lower is better; over 0.45 means try again in steadier light).";
        if (!blinked) notes += " I didn't see a clear blink, so the live check will learn your blink at sign-in.";
        _enrolDetail.Text = notes;
        await RefreshStatusAsync();
    }

    // ---------------- test ----------------

    private void ToggleTest()
    {
        if (_mode == Mode.Test) { _mode = Mode.Idle; _testStart.Text = "Start test"; return; }
        _liveness = new LivenessDetector(_settings.Liveness, _lastTemplate?.OpenEyeRatio ?? 0);
        _mode = Mode.Test;
        _testStart.Text = "Stop test";
        _testResult.Text = "Look at the camera...";
    }

    private Color TestFrame(FaceAnalysis? a, double t)
    {
        if (a == null) { _testResult.Text = "No face in view"; return Color.Gold; }
        if (!_queryInFlight && t - _lastQuery > 0.25 && _engine != null)
        {
            _queryInFlight = true; _lastQuery = t;
            var probe = a.ToProbe();
            var analysis = a;
            _ = Task.Run(async () =>
            {
                var r = await _client.SendAsync(new PipeRequest { Op = Ops.TestMatch, Probe = probe, EmbedderId = _engine.EmbedderId });
                BeginInvoke(() =>
                {
                    _queryInFlight = false;
                    if (!r.Ok) { _testResult.Text = r.Error ?? "Error"; return; }
                    bool match = r.IsMatch == true;
                    bool facePassed = r.FaceDistance <= r.FaceThreshold;
                    if (facePassed) _liveness?.Feed(new LivenessFrame(t, analysis.EyeAspectRatio, analysis.Yaw, analysis.Pitch, analysis.Roll));
                    bool live = _liveness?.IsLive ?? false;
                    _testResult.Text = match ? (live ? "Match, and a live person: this would unlock" : "Match. " + _liveness?.Hint) : "No match: " + r.Message;
                    _testResult.ForeColor = match && live ? Color.DarkGreen : match ? Color.DarkOrange : Color.DarkRed;
                    _testDetail.Text = $"Face distance {r.FaceDistance:0.000} (limit {r.FaceThreshold:0.000})\nEye similarity {r.EyeSimilarity:0.000} (needs {_settings.EyeThreshold:0.00})\nBlinks seen {_liveness?.Blinks ?? 0}";
                });
            });
        }
        return _testResult.ForeColor == Color.DarkGreen ? Color.LimeGreen : Color.Gold;
    }

    // ---------------- password and settings ----------------

    private async Task SavePasswordAsync()
    {
        _savePassword.Enabled = false;
        _passwordResult.Text = "Checking with Windows...";
        var req = new PipeRequest { Op = Ops.SetCredential, UserName = _user.Text.Trim(), Domain = _domain.Text.Trim(), Password = _password.Text };
        _password.Text = "";
        var r = await _client.SendAsync(req);
        _passwordResult.Text = r.Ok ? r.Message : r.Error;
        _passwordResult.ForeColor = r.Ok ? Color.DarkGreen : Color.DarkRed;
        _savePassword.Enabled = true;
        await RefreshStatusAsync();
    }

    private void ShowSettings()
    {
        _cameraIndex.SelectedIndex = _settings.CameraIndex + 1;
        _timeout.Value = _settings.SignInTimeoutSeconds;
        _livenessMode.SelectedIndex = (int)_settings.Liveness;
        _strictness.Value = (int)Math.Round(_settings.Strictness * 100);
        _walkAway.Checked = _settings.WalkAwayLockEnabled;
        _walkAwaySeconds.Value = _settings.WalkAwaySeconds;
    }

    private async Task SaveSettingsAsync()
    {
        if (_livenessMode.SelectedIndex == (int)LivenessMode.Off &&
            MessageBox.Show(this, "With the live-person check off, a photo of you could unlock this PC. Turn it off anyway?", Text,
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
            return;
        int oldCamera = _settings.CameraIndex;
        _settings.CameraIndex = _cameraIndex.SelectedIndex - 1;
        _settings.SignInTimeoutSeconds = (int)_timeout.Value;
        _settings.Liveness = (LivenessMode)Math.Max(0, _livenessMode.SelectedIndex);
        _settings.Strictness = _strictness.Value / 100f;
        _settings.WalkAwayLockEnabled = _walkAway.Checked;
        _settings.WalkAwaySeconds = (int)_walkAwaySeconds.Value;
        var r = await _client.SendAsync(new PipeRequest { Op = Ops.SetSettings, Settings = _settings });
        _settingsResult.Text = r.Ok ? "Saved." : r.Error;
        if (r.Ok && r.Settings != null) { _settings = r.Settings; ShowSettings(); }
        if (_settings.CameraIndex != oldCamera) _camera?.Start(_settings.CameraIndex);
    }

    private async Task RemoveAllAsync()
    {
        if (MessageBox.Show(this, "Remove your saved face and Windows password from Eye Unlock? The Eye unlock sign-in option will disappear until you enrol again.",
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        var r = await _client.SendAsync(new PipeRequest { Op = Ops.ClearAll });
        _settingsResult.Text = r.Ok ? r.Message : r.Error;
        _lastTemplate = null;
        await RefreshStatusAsync();
    }
}
