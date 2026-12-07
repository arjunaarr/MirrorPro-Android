using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace MirroringApp
{
    public partial class MainWindow : Window
    {
        // ── scrcpy process ──
        private Process _scrcpyProcess;
        private bool    _isRecording;
        private bool    _isTransitioning;
        private bool    _resumeMirrorAfterRecord;
        private string  _recordPath;

        // ── device ──
        private string _connectedSerial;
        private bool   _isPollingDevice;

        // ── paths ──
        private readonly string _scrcpyDir;
        private readonly string _scrcpyPath;
        private readonly string _adbPath;
        private readonly string _settingsPath;

        // ── timers ──
        private DispatcherTimer _sessionTimer;
        private DispatcherTimer _devicePollTimer;
        private int _sessionSeconds;

        // ── auto-restart ──
        private string _lastArgs;
        private bool   _userStopped;

        // ── state tracking ──
        private bool _isApplyingPreset;
        private string _activePreset = "gaming";

        public MainWindow()
        {
            InitializeComponent();
            RootFrame.SizeChanged += (s, e) =>
            {
                RootFrame.Clip = new RectangleGeometry(new Rect(0, 0, RootFrame.ActualWidth, RootFrame.ActualHeight), 20, 20);
            };

            _scrcpyDir    = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "scrcpy");
            _scrcpyPath   = Path.Combine(_scrcpyDir, "scrcpy.exe");
            _adbPath      = Path.Combine(_scrcpyDir, "adb.exe");
            _settingsPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "settings.json");

            SetupSessionTimer();
            SetupDevicePoller();
            SetupInputListeners();

            LoadSettings();
            SetRunningState(false);

            Log("Mirror Pro initialized successfully.", LogColor.Info);
            Log("Ready. Hubungkan perangkat Android via USB.", LogColor.Normal);
        }

        private bool IsScrcpyRunning() => _scrcpyProcess != null && !_scrcpyProcess.HasExited;

        // ════════════════════════════════════════════
        //  WINDOW CHROME & NAVIGATION
        // ════════════════════════════════════════════

        private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed)
                DragMove();
        }

        private void btnMinimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
        private void btnClose_Click(object sender, RoutedEventArgs e) => Close();

        private void btnNavSettings_Click(object sender, RoutedEventArgs e) => SwitchTab(true);
        private void btnNavLog_Click(object sender, RoutedEventArgs e) => SwitchTab(false);

        private void SwitchTab(bool showSettings)
        {
            pnlSettingsView.Visibility = showSettings ? Visibility.Visible : Visibility.Collapsed;
            pnlLogView.Visibility      = showSettings ? Visibility.Collapsed : Visibility.Visible;

            btnNavSettings.Background  = BrushFromHex(showSettings ? "#2AFFFFFF" : "#00000000");
            btnNavSettings.BorderBrush = BrushFromHex(showSettings ? "#33FFFFFF" : "#00000000");
            btnNavLog.Background       = BrushFromHex(showSettings ? "#00000000" : "#2AFFFFFF");
            btnNavLog.BorderBrush      = BrushFromHex(showSettings ? "#00000000" : "#33FFFFFF");
        }

        // ════════════════════════════════════════════
        //  INPUT LISTENERS
        // ════════════════════════════════════════════

        private void SetupInputListeners()
        {
            SelectionChangedEventHandler onCombo = (s, e) =>
            {
                if (!_isApplyingPreset)
                {
                    HighlightPresetBtn("custom");
                    SaveSettings();
                }
            };
            RoutedEventHandler onCheck = (s, e) =>
            {
                if (!_isApplyingPreset)
                {
                    HighlightPresetBtn("custom");
                    SaveSettings();
                }
            };

            cmbResolution.SelectionChanged += onCombo;
            cmbFps.SelectionChanged        += onCombo;
            cmbBitrate.SelectionChanged    += onCombo;
            cmbCodec.SelectionChanged      += onCombo;
            cmbAudioMode.SelectionChanged  += onCombo;

            chkBorderless.Checked      += onCheck; chkBorderless.Unchecked      += onCheck;
            chkFullscreen.Checked      += onCheck; chkFullscreen.Unchecked      += onCheck;
            chkStayAwake.Checked       += onCheck; chkStayAwake.Unchecked       += onCheck;
            chkTurnScreenOff.Checked   += onCheck; chkTurnScreenOff.Unchecked   += onCheck;
            chkNoControl.Checked       += onCheck; chkNoControl.Unchecked       += onCheck;
            chkAutoRestart.Checked     += onCheck; chkAutoRestart.Unchecked     += onCheck;
        }

        // ════════════════════════════════════════════
        //  TIMERS & ASYNC DEVICE POLLER
        // ════════════════════════════════════════════

        private void SetupSessionTimer()
        {
            _sessionTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _sessionTimer.Tick += (s, e) =>
            {
                _sessionSeconds++;
                int h = _sessionSeconds / 3600;
                int m = (_sessionSeconds % 3600) / 60;
                int sec = _sessionSeconds % 60;
                lblTimerValue.Text = $"{h:D2}:{m:D2}:{sec:D2}";
            };
        }

        private void SetupDevicePoller()
        {
            _devicePollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            _devicePollTimer.Tick += async (s, e) => await RefreshDeviceAsync();
            _devicePollTimer.Start();
            _ = RefreshDeviceAsync();
        }

        private async Task RefreshDeviceAsync()
        {
            if (_isPollingDevice || !File.Exists(_adbPath)) return;
            _isPollingDevice = true;

            try
            {
                var (serial, model) = await Task.Run(() =>
                {
                    try
                    {
                        var psi = new ProcessStartInfo
                        {
                            FileName               = _adbPath,
                            Arguments              = "devices",
                            UseShellExecute        = false,
                            CreateNoWindow         = true,
                            RedirectStandardOutput = true,
                            WorkingDirectory       = _scrcpyDir
                        };
                        using var p = Process.Start(psi);
                        string output = p.StandardOutput.ReadToEnd();
                        p.WaitForExit(2000);

                        foreach (var line in output.Split('\n'))
                        {
                            var t = line.Trim();
                            if (t.Length > 0 && !t.StartsWith("List") && t.Contains("\t"))
                            {
                                var parts = t.Split('\t');
                                if (parts.Length >= 2 && parts[1].Trim() == "device")
                                {
                                    string foundSerial = parts[0].Trim();
                                    string foundModel  = GetDeviceModel(foundSerial);
                                    return (foundSerial, foundModel);
                                }
                            }
                        }
                    }
                    catch { }
                    return ((string)null, (string)null);
                });

                _connectedSerial = serial;

                if (serial != null)
                {
                    lblDeviceName.Text         = string.IsNullOrEmpty(model) ? serial : model;
                    lblDeviceStatus.Text       = "● Connected";
                    lblDeviceStatus.Foreground = BrushFromHex("#30D158");
                }
                else
                {
                    lblDeviceName.Text         = "No Device";
                    lblDeviceStatus.Text       = "● Disconnected";
                    lblDeviceStatus.Foreground = BrushFromHex("#FF6961");
                }

                UpdateActionButtons();
            }
            finally
            {
                _isPollingDevice = false;
            }
        }

        private string GetDeviceModel(string serial)
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName               = _adbPath,
                    Arguments              = $"-s {serial} shell getprop ro.product.model",
                    UseShellExecute        = false,
                    CreateNoWindow         = true,
                    RedirectStandardOutput = true,
                    WorkingDirectory       = _scrcpyDir
                };
                using var p = Process.Start(psi);
                string model = p.StandardOutput.ReadToEnd().Trim();
                p.WaitForExit(2000);
                return model;
            }
            catch { return null; }
        }

        // ════════════════════════════════════════════
        //  SETTINGS (JSON)
        // ════════════════════════════════════════════

        private void SaveSettings()
        {
            try
            {
                var s = new AppSettings
                {
                    Preset        = _activePreset,
                    Resolution    = cmbResolution.SelectedIndex,
                    Fps           = cmbFps.SelectedIndex,
                    Bitrate       = cmbBitrate.SelectedIndex,
                    Codec         = cmbCodec.SelectedIndex,
                    Borderless    = chkBorderless.IsChecked == true,
                    Fullscreen    = chkFullscreen.IsChecked == true,
                    StayAwake     = chkStayAwake.IsChecked == true,
                    TurnScreenOff = chkTurnScreenOff.IsChecked == true,
                    NoControl     = chkNoControl.IsChecked == true,
                    AudioMode     = cmbAudioMode.SelectedIndex,
                    AutoRestart   = chkAutoRestart.IsChecked == true
                };
                File.WriteAllText(_settingsPath,
                    JsonSerializer.Serialize(s, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch { }
        }

        private void LoadSettings()
        {
            if (!File.Exists(_settingsPath))
            {
                ApplyPreset("gaming");
                return;
            }
            try
            {
                var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_settingsPath));
                _isApplyingPreset = true;

                SetSafeIndex(cmbResolution, s.Resolution);
                SetSafeIndex(cmbFps,        s.Fps);
                SetSafeIndex(cmbBitrate,    s.Bitrate);
                SetSafeIndex(cmbCodec,      s.Codec);

                chkBorderless.IsChecked    = s.Borderless;
                chkFullscreen.IsChecked    = s.Fullscreen;
                chkStayAwake.IsChecked     = s.StayAwake;
                chkTurnScreenOff.IsChecked = s.TurnScreenOff;
                chkNoControl.IsChecked     = s.NoControl;
                SetSafeIndex(cmbAudioMode, s.AudioMode);
                chkAutoRestart.IsChecked   = s.AutoRestart;

                _isApplyingPreset = false;
                HighlightPresetBtn(s.Preset ?? "custom");
            }
            catch
            {
                _isApplyingPreset = false;
                ApplyPreset("gaming");
            }
        }

        private void SetSafeIndex(ComboBox c, int idx)
        {
            if (idx >= 0 && idx < c.Items.Count) c.SelectedIndex = idx;
        }

        // ════════════════════════════════════════════
        //  PRESETS
        // ════════════════════════════════════════════

        private void Preset_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is string preset)
            {
                ApplyPreset(preset);
                SaveSettings();
            }
        }

        private void ApplyPreset(string preset)
        {
            _isApplyingPreset = true;
            HighlightPresetBtn(preset);

            switch (preset)
            {
                case "gaming":
                    SetSafeIndex(cmbResolution, 0);
                    SetSafeIndex(cmbFps,        0);
                    SetSafeIndex(cmbBitrate,    0);
                    SetSafeIndex(cmbCodec,      1);
                    chkBorderless.IsChecked    = true;
                    chkFullscreen.IsChecked    = false;
                    chkStayAwake.IsChecked     = true;
                    chkTurnScreenOff.IsChecked = false;
                    chkNoControl.IsChecked     = false;
                    SetSafeIndex(cmbAudioMode, 0);
                    chkAutoRestart.IsChecked   = false;
                    break;

                case "streaming":
                    SetSafeIndex(cmbResolution, 0);
                    SetSafeIndex(cmbFps,        0);
                    SetSafeIndex(cmbBitrate,    1);
                    SetSafeIndex(cmbCodec,      0);
                    chkBorderless.IsChecked    = true;
                    chkFullscreen.IsChecked    = false;
                    chkStayAwake.IsChecked     = false;
                    chkTurnScreenOff.IsChecked = true;
                    chkNoControl.IsChecked     = true;
                    SetSafeIndex(cmbAudioMode, 0);
                    chkAutoRestart.IsChecked   = true;
                    break;

                case "lowlatency":
                    SetSafeIndex(cmbResolution, 1);
                    SetSafeIndex(cmbFps,        1);
                    SetSafeIndex(cmbBitrate,    2);
                    SetSafeIndex(cmbCodec,      0);
                    chkBorderless.IsChecked    = true;
                    chkFullscreen.IsChecked    = false;
                    chkStayAwake.IsChecked     = true;
                    chkTurnScreenOff.IsChecked = false;
                    chkNoControl.IsChecked     = false;
                    SetSafeIndex(cmbAudioMode, 0);
                    chkAutoRestart.IsChecked   = false;
                    break;
            }

            _isApplyingPreset = false;
        }

        private void HighlightPresetBtn(string preset)
        {
            _activePreset = preset;
            SetPresetStyle(btnPresetGaming,    preset == "gaming");
            SetPresetStyle(btnPresetStreaming, preset == "streaming");
            SetPresetStyle(btnPresetLowLat,    preset == "lowlatency");
            SetPresetStyle(btnPresetCustom,    preset == "custom");
        }

        private void SetPresetStyle(Button b, bool active)
        {
            b.Background  = BrushFromHex(active ? "#0A84FF" : "#00000000");
            b.BorderBrush = BrushFromHex(active ? "#33FFFFFF" : "#00000000");
        }

        // ════════════════════════════════════════════
        //  BUILD ARGS
        // ════════════════════════════════════════════

        private string GetComboText(ComboBox c) => (c.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "";

        private string BuildArgs()
        {
            string res       = GetComboText(cmbResolution).Split(' ')[0];
            string fps       = GetComboText(cmbFps).Split(' ')[0];
            string bitrateT  = GetComboText(cmbBitrate).Split(' ')[0];
            int    bitrateBps = int.Parse(bitrateT) * 1_000_000;
            string codec     = GetComboText(cmbCodec).Split(' ')[0];

            string args = $"--max-size {res} --max-fps {fps} --video-bit-rate {bitrateBps} --video-codec {codec}";

            if (!string.IsNullOrEmpty(_connectedSerial))
                args = $"-s \"{_connectedSerial}\" " + args;

            if (chkBorderless.IsChecked == true)                                  args += " --window-borderless";
            if (chkFullscreen.IsChecked == true)                                  args += " --fullscreen";
            if (chkStayAwake.IsChecked == true && chkNoControl.IsChecked != true) args += " --stay-awake";
            if (chkTurnScreenOff.IsChecked == true)                               args += " --turn-screen-off";
            if (chkNoControl.IsChecked == true)                                   args += " --no-control";

            switch (cmbAudioMode.SelectedIndex)
            {
                case 0: args += " --audio-source=playback"; break;
                case 1: args += " --audio-source=playback --audio-dup"; break;
                case 3: args += " --no-audio"; break;
            }

            return args;
        }

        // ════════════════════════════════════════════
        //  START / STOP
        // ════════════════════════════════════════════

        private void btnStart_Click(object sender, RoutedEventArgs e)
        {
            if (_isTransitioning || IsScrcpyRunning())
            {
                Log("Already running.", LogColor.Warn);
                return;
            }
            if (!File.Exists(_scrcpyPath))
            {
                Log($"scrcpy.exe not found: {_scrcpyPath}", LogColor.Error);
                MessageBox.Show($"scrcpy.exe not found:\n{_scrcpyPath}", "Not Found",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            _userStopped = false;
            _isRecording = false;
            _resumeMirrorAfterRecord = false;
            string args = BuildArgs();
            _lastArgs   = args;
            SaveSettings();
            StartScrcpy(args);
        }

        private async void btnStop_Click(object sender, RoutedEventArgs e)
        {
            if (_isTransitioning) return;
            _userStopped = true;
            _resumeMirrorAfterRecord = false;
            bool wasRecording = _isRecording;
            string savedPath  = _recordPath;

            await StopScrcpyAsync();

            if (wasRecording && !string.IsNullOrEmpty(savedPath))
                LogSavedRecording(savedPath);
        }

        private void StartScrcpy(string args)
        {
            Log("─────────────────────────────────────────────", LogColor.Muted);
            Log(_isRecording ? "● Starting scrcpy recording..." : "▶ Starting scrcpy engine...", LogColor.Info);
            Log("  Arguments: " + args, LogColor.Muted);

            var si = new ProcessStartInfo
            {
                FileName               = _scrcpyPath,
                Arguments              = args,
                UseShellExecute        = false,
                CreateNoWindow         = true,
                WorkingDirectory       = _scrcpyDir,
                RedirectStandardError  = true,
                RedirectStandardOutput = true
            };

            var proc = new Process { StartInfo = si, EnableRaisingEvents = true };
            _scrcpyProcess = proc;

            proc.OutputDataReceived += (s, ev) =>
            {
                if (!string.IsNullOrEmpty(ev.Data) && ReferenceEquals(_scrcpyProcess, proc))
                    SafeLog(ev.Data, LogColor.Normal);
            };

            proc.ErrorDataReceived += (s, ev) =>
            {
                if (!string.IsNullOrEmpty(ev.Data) && ReferenceEquals(_scrcpyProcess, proc))
                {
                    bool isErr = ev.Data.StartsWith("E") || ev.Data.Contains("ERROR");
                    SafeLog(ev.Data, isErr ? LogColor.Error : LogColor.Normal);
                }
            };

            proc.Exited += (s, ev) =>
            {
                Dispatcher.BeginInvoke(() =>
                {
                    if (!ReferenceEquals(_scrcpyProcess, proc)) return;

                    Log("── scrcpy process ended ──", LogColor.Muted);

                    bool wasRecording = _isRecording;
                    string savedPath  = _recordPath;

                    _isRecording = false;
                    _scrcpyProcess = null;
                    SetRunningState(false);

                    if (wasRecording && !string.IsNullOrEmpty(savedPath))
                    {
                        LogSavedRecording(savedPath);
                    }
                    else if (chkAutoRestart.IsChecked == true && !_userStopped && !wasRecording)
                    {
                        Log("⟳ Connection lost. Reconnecting in 3s...", LogColor.Warn);
                        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
                        t.Tick += (ts, te) =>
                        {
                            t.Stop();
                            if (!_userStopped && !IsScrcpyRunning())
                                StartScrcpy(_lastArgs);
                        };
                        t.Start();
                    }
                });
            };

            try
            {
                proc.Start();
                proc.BeginOutputReadLine();
                proc.BeginErrorReadLine();
                SetRunningState(true);
                Log($"Process started with PID: {proc.Id}", LogColor.Normal);
            }
            catch (Exception ex)
            {
                if (ReferenceEquals(_scrcpyProcess, proc))
                    _scrcpyProcess = null;
                _isRecording = false;
                SetRunningState(false);
                Log("[ERROR] " + ex.Message, LogColor.Error);
                MessageBox.Show("Failed to start scrcpy:\n" + ex.Message, "Execution Error",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async Task StopScrcpyAsync()
        {
            var proc = _scrcpyProcess;
            _scrcpyProcess = null;
            _isRecording = false;

            if (proc != null)
            {
                Log("■ Stopping mirror session...", LogColor.Warn);
                _isTransitioning = true;
                UpdateActionButtons();

                await Task.Run(() =>
                {
                    try
                    {
                        if (!proc.HasExited)
                        {
                            bool sentClose = proc.CloseMainWindow();
                            int waitMs = sentClose ? 5000 : 1200;
                            if (!proc.WaitForExit(waitMs) && !proc.HasExited)
                                proc.Kill();
                        }
                    }
                    catch { }
                    finally
                    {
                        try { proc.Dispose(); } catch { }
                    }
                });

                _isTransitioning = false;
            }

            SetRunningState(false);
        }

        private void StopScrcpySync()
        {
            var proc = _scrcpyProcess;
            _scrcpyProcess = null;
            _isRecording = false;

            if (proc != null)
            {
                try
                {
                    if (!proc.HasExited)
                    {
                        bool sentClose = proc.CloseMainWindow();
                        if (!proc.WaitForExit(sentClose ? 3000 : 800) && !proc.HasExited)
                            proc.Kill();
                    }
                }
                catch { }
                finally
                {
                    try { proc.Dispose(); } catch { }
                }
            }
        }

        // ════════════════════════════════════════════
        //  RECORD (Single-Window Seamless Switch)
        // ════════════════════════════════════════════

        private async void btnRecord_Click(object sender, RoutedEventArgs e)
        {
            if (_isTransitioning) return;

            if (_isRecording)
            {
                _userStopped = true;
                string savedPath = _recordPath;
                bool shouldResume = _resumeMirrorAfterRecord;
                _resumeMirrorAfterRecord = false;

                await StopScrcpyAsync();
                LogSavedRecording(savedPath);

                if (shouldResume && !string.IsNullOrEmpty(_connectedSerial))
                {
                    Log("▶ Melanjutkan sesi mirroring...", LogColor.Info);
                    _userStopped = false;
                    string mirrorArgs = BuildArgs();
                    _lastArgs = mirrorArgs;
                    StartScrcpy(mirrorArgs);
                }
                else if (File.Exists(savedPath))
                {
                    MessageBox.Show("Recording successfully saved:\n" + savedPath, "Video Saved",
                        MessageBoxButton.OK, MessageBoxImage.Information);
                }
                return;
            }

            if (!File.Exists(_scrcpyPath))
            {
                Log("scrcpy.exe not found.", LogColor.Error);
                return;
            }

            if (string.IsNullOrEmpty(_connectedSerial))
            {
                Log("Tidak ada perangkat terhubung.", LogColor.Warn);
                MessageBox.Show("Hubungkan perangkat Android terlebih dahulu.", "No Device",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var dlg = new SaveFileDialog
            {
                Filter        = "MP4 Video|*.mp4|MKV Video|*.mkv",
                DefaultExt    = ".mp4",
                AddExtension  = true,
                ValidateNames = true,
                FileName      = "mirror_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".mp4"
            };
            if (dlg.ShowDialog() != true) return;
            _recordPath = dlg.FileName;

            bool wasMirroring = IsScrcpyRunning();
            _resumeMirrorAfterRecord = wasMirroring;

            if (wasMirroring)
            {
                Log("⟳ Beralih ke mode Record (menutup jendela mirror sementara agar tidak dobel)...", LogColor.Info);
                _userStopped = true;
                await StopScrcpyAsync();
                await Task.Delay(250);
            }

            _userStopped = false;
            string args = BuildArgs() + $" --record \"{_recordPath}\"";
            if (cmbAudioMode.SelectedIndex == 3)
                Log("⚠ Audio Mode sedang Mute (--no-audio), rekaman tidak akan bersuara.", LogColor.Warn);
            else if (_recordPath.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase))
                args += " --audio-codec=aac";
            _lastArgs = args;
            SaveSettings();

            Log("─────────────────────────────────────────────", LogColor.Muted);
            Log("● Starting recording to: " + _recordPath, LogColor.Warn);

            _isRecording = true;
            StartScrcpy(args);
        }

        private void LogSavedRecording(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            if (File.Exists(path))
            {
                double mb = new FileInfo(path).Length / (1024.0 * 1024.0);
                Log($"● Recording saved ({mb:F1} MB): {path}", LogColor.Info);
            }
            else
            {
                Log("⚠ File rekaman tidak ditemukan: " + path, LogColor.Warn);
            }
        }

        // ════════════════════════════════════════════
        //  SCREENSHOT
        // ════════════════════════════════════════════

        private async void btnScreenshot_Click(object sender, RoutedEventArgs e)
        {
            if (!File.Exists(_adbPath))
            {
                Log("adb.exe not found.", LogColor.Error);
                return;
            }
            if (string.IsNullOrEmpty(_connectedSerial))
            {
                Log("Tidak ada perangkat terhubung untuk screenshot.", LogColor.Warn);
                return;
            }

            string serial     = _connectedSerial;
            string savePath   = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
                "screenshot_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".png");
            string remotePath = "/sdcard/screenshot_tmp.png";

            btnScreenshot.IsEnabled = false;
            btnScreenshot.Content   = "Capturing...";

            try
            {
                await Task.Run(() =>
                {
                    RunAdb($"-s \"{serial}\" shell screencap -p {remotePath}");
                    RunAdb($"-s \"{serial}\" pull {remotePath} \"{savePath}\"");
                    RunAdb($"-s \"{serial}\" shell rm {remotePath}");
                });

                if (File.Exists(savePath) && new FileInfo(savePath).Length > 0)
                {
                    Log("Screenshot captured: " + savePath, LogColor.Info);
                    MessageBox.Show("Screenshot saved to Desktop:\n" + savePath, "Screenshot Saved",
                        MessageBoxButton.OK, MessageBoxImage.Information);
                }
                else
                {
                    Log("[ERROR] Screenshot gagal diambil dari perangkat.", LogColor.Error);
                }
            }
            catch (Exception ex)
            {
                Log("[ERROR] Screenshot failed: " + ex.Message, LogColor.Error);
            }
            finally
            {
                btnScreenshot.Content = "Capture Screenshot";
                UpdateActionButtons();
            }
        }

        private void RunAdb(string args)
        {
            using var p = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName         = _adbPath,
                    Arguments        = args,
                    UseShellExecute  = false,
                    CreateNoWindow   = true,
                    WorkingDirectory = _scrcpyDir
                }
            };
            p.Start();
            p.WaitForExit(5000);
        }

        // ════════════════════════════════════════════
        //  LOG COLORING
        // ════════════════════════════════════════════

        private enum LogColor { Normal, Info, Warn, Error, Muted }

        private void Log(string msg, LogColor c = LogColor.Normal)
        {
            string time = DateTime.Now.ToString("HH:mm:ss");
            string hex = c switch
            {
                LogColor.Info   => "#38BDF8",
                LogColor.Warn   => "#FBBF24",
                LogColor.Error  => "#F87171",
                LogColor.Muted  => "#64748B",
                _               => "#E2E8F0"
            };

            var p = new Paragraph { Margin = new Thickness(0, 1, 0, 1) };
            p.Inlines.Add(new Run(time + "  ") { Foreground = BrushFromHex("#475569") });
            p.Inlines.Add(new Run(msg) { Foreground = BrushFromHex(hex) });
            txtLog.Document.Blocks.Add(p);
            txtLog.ScrollToEnd();
        }

        private void SafeLog(string msg, LogColor c = LogColor.Normal)
        {
            Dispatcher.BeginInvoke(() => Log(msg, c));
        }

        private void btnClearLog_Click(object sender, RoutedEventArgs e) => txtLog.Document.Blocks.Clear();

        // ════════════════════════════════════════════
        //  UI STATE SYNC
        // ════════════════════════════════════════════

        private void UpdateActionButtons()
        {
            bool running  = IsScrcpyRunning();
            bool deviceOk = !string.IsNullOrEmpty(_connectedSerial);
            bool busy     = _isTransitioning;

            btnStart.IsEnabled  = !busy && !running && deviceOk;
            btnStart.Background = BrushFromHex((!busy && !running && deviceOk) ? "#0A84FF" : "#14FFFFFF");

            btnStop.IsEnabled   = !busy && running;
            btnStop.Background  = BrushFromHex((!busy && running) ? "#FF453A" : "#14FFFFFF");

            btnRecord.IsEnabled = !busy && (_isRecording || deviceOk);
            if (_isRecording)
            {
                btnRecord.Content    = "■  Stop Recording";
                btnRecord.Background = BrushFromHex("#FF453A");
            }
            else
            {
                btnRecord.Content    = running ? "●  Switch to Record" : "●  Record Video";
                btnRecord.Background = BrushFromHex("#14FFFFFF");
            }

            btnScreenshot.IsEnabled = deviceOk && (btnScreenshot.Content?.ToString() == "Capture Screenshot");
        }

        private void SetSettingsEditable(bool editable)
        {
            btnPresetGaming.IsEnabled    = editable;
            btnPresetStreaming.IsEnabled = editable;
            btnPresetLowLat.IsEnabled    = editable;
            btnPresetCustom.IsEnabled    = editable;

            cmbResolution.IsEnabled    = editable;
            cmbFps.IsEnabled           = editable;
            cmbBitrate.IsEnabled       = editable;
            cmbCodec.IsEnabled         = editable;

            chkBorderless.IsEnabled    = editable;
            chkFullscreen.IsEnabled    = editable;
            chkStayAwake.IsEnabled     = editable;
            chkTurnScreenOff.IsEnabled = editable;
            chkNoControl.IsEnabled     = editable;
            cmbAudioMode.IsEnabled     = editable;
            chkAutoRestart.IsEnabled   = editable;
        }

        private void SetRunningState(bool running)
        {
            UpdateActionButtons();
            SetSettingsEditable(!running);

            if (running)
            {
                _sessionSeconds = 0;
                lblTimerValue.Text = "00:00:00";
                _sessionTimer.Start();

                if (_isRecording)
                {
                    lblTimerTitle.Text         = "RECORDING DURATION";
                    lblTimerTitle.Foreground   = BrushFromHex("#FF6961");
                    lblTimerValue.Foreground   = BrushFromHex("#FF6961");
                    lblHeaderStatus.Text       = "Status: Recording";
                    lblHeaderStatus.Foreground = BrushFromHex("#FF6961");
                }
                else
                {
                    lblTimerTitle.Text         = "SESSION DURATION";
                    lblTimerTitle.Foreground   = BrushFromHex("#64D2FF");
                    lblTimerValue.Foreground   = BrushFromHex("#64D2FF");
                    lblHeaderStatus.Text       = "Status: Mirroring";
                    lblHeaderStatus.Foreground = BrushFromHex("#30D158");
                }
            }
            else
            {
                _sessionTimer.Stop();
                lblTimerTitle.Text         = "SESSION DURATION";
                lblTimerTitle.Foreground   = BrushFromHex("#64D2FF");
                lblTimerValue.Foreground   = BrushFromHex("#64D2FF");
                lblHeaderStatus.Text       = "Status: Idle";
                lblHeaderStatus.Foreground = BrushFromHex("#CBD5E1");
            }
        }

        private static SolidColorBrush BrushFromHex(string hex) =>
            (SolidColorBrush)new BrushConverter().ConvertFromString(hex);

        protected override void OnClosed(EventArgs e)
        {
            _userStopped = true;
            _devicePollTimer.Stop();
            _sessionTimer.Stop();
            StopScrcpySync();
            SaveSettings();
            base.OnClosed(e);
        }
    }

    internal class AppSettings
    {
        public string Preset        { get; set; } = "gaming";
        public int    Resolution    { get; set; }
        public int    Fps           { get; set; }
        public int    Bitrate       { get; set; }
        public int    Codec         { get; set; }
        public bool   Borderless    { get; set; } = true;
        public bool   Fullscreen    { get; set; }
        public bool   StayAwake     { get; set; } = true;
        public bool   TurnScreenOff { get; set; }
        public bool   NoControl     { get; set; }
        public int    AudioMode     { get; set; } = 0;
        public bool   AutoRestart   { get; set; }
    }
}
