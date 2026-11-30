using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NAudio.CoreAudioApi;

namespace AVM
{
    public partial class MainWindow : Window, INotifyPropertyChanged
    {
        private readonly ObservableCollection<ProcessAudioItem> _processes = new();
        private readonly List<AudioDeviceOwner> _deviceOwners = new();

        private string _status = "Готово";
        private bool _isRefreshing;

        private const int HOTKEY_ID = 0xA11;
        private const int WM_HOTKEY = 0x0312;
        private const uint MOD_ALT = 0x0001;
        private const uint MOD_CONTROL = 0x0002;
        private const uint MOD_SHIFT = 0x0004;
        private const uint MOD_WIN = 0x0008;

        private uint _hotkeyModifiers = MOD_CONTROL | MOD_ALT;
        private uint _hotkeyKey = (uint)KeyInterop.VirtualKeyFromKey(Key.A);
        private bool _capturingHotkey;
        private HwndSource? _hotkeySource;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        public event PropertyChangedEventHandler? PropertyChanged;

        public ObservableCollection<ProcessAudioItem> Processes => _processes;

        public int ProcessCount => _processes.Count;

        public string Status
        {
            get => _status;
            set
            {
                if (_status == value)
                    return;

                _status = value;
                OnPropertyChanged(nameof(Status));
            }
        }

        public MainWindow()
        {
            InitializeComponent();
            DataContext = this;

            Loaded += MainWindow_Loaded;
            Closed += MainWindow_Closed;
            SourceInitialized += MainWindow_SourceInitialized;
            PreviewKeyDown += MainWindow_PreviewKeyDown;
        }

        private void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            RefreshAudioSessions();
        }

        private void MainWindow_Closed(object? sender, EventArgs e)
        {
            IntPtr handle = new WindowInteropHelper(this).Handle;
            UnregisterHotKey(handle, HOTKEY_ID);
            _hotkeySource?.RemoveHook(HotkeyWndProc);
            ReleaseAudioResources();
        }

        private void Refresh_Click(object sender, RoutedEventArgs e)
        {
            RefreshAudioSessions();
        }

        private void Close_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void Minimize_Click(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState.Minimized;
        }

        private void Hotkey_Click(object sender, RoutedEventArgs e)
        {
            _capturingHotkey = true;
            Status = "Нажми клавишу или сочетание для горячей клавиши (Esc — отмена)";
            Activate();
            Focus();
        }

        private void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (!_capturingHotkey)
                return;

            Key key = e.Key == Key.System ? e.SystemKey : e.Key;

            if (key == Key.Escape)
            {
                _capturingHotkey = false;
                Status = "Назначение горячей клавиши отменено";
                e.Handled = true;
                return;
            }

            if (key == Key.LeftCtrl || key == Key.RightCtrl ||
                key == Key.LeftAlt || key == Key.RightAlt ||
                key == Key.LeftShift || key == Key.RightShift ||
                key == Key.LWin || key == Key.RWin)
            {
                e.Handled = true;
                return;
            }

            uint modifiers = 0;
            ModifierKeys pressed = Keyboard.Modifiers;

            if ((pressed & ModifierKeys.Control) != 0) modifiers |= MOD_CONTROL;
            if ((pressed & ModifierKeys.Alt) != 0) modifiers |= MOD_ALT;
            if ((pressed & ModifierKeys.Shift) != 0) modifiers |= MOD_SHIFT;
            if ((pressed & ModifierKeys.Windows) != 0) modifiers |= MOD_WIN;

            uint virtualKey = (uint)KeyInterop.VirtualKeyFromKey(key);
            if (virtualKey == 0)
            {
                Status = "Эту клавишу назначить нельзя";
                _capturingHotkey = false;
                e.Handled = true;
                return;
            }

            _hotkeyModifiers = modifiers;
            _hotkeyKey = virtualKey;
            _capturingHotkey = false;
            RegisterAppHotkey();
            e.Handled = true;
        }

        private void MainWindow_SourceInitialized(object? sender, EventArgs e)
        {
            IntPtr handle = new WindowInteropHelper(this).Handle;
            _hotkeySource = HwndSource.FromHwnd(handle);
            _hotkeySource?.AddHook(HotkeyWndProc);
            RegisterAppHotkey();
        }

        private void RegisterAppHotkey()
        {
            IntPtr handle = new WindowInteropHelper(this).Handle;
            UnregisterHotKey(handle, HOTKEY_ID);

            if (RegisterHotKey(handle, HOTKEY_ID, _hotkeyModifiers, _hotkeyKey))
            {
                Status = "Горячая клавиша назначена";
            }
            else
            {
                Status = "Не удалось назначить горячую клавишу (возможно, занята)";
            }
        }

        private IntPtr HotkeyWndProc(
            IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_HOTKEY && wParam.ToInt32() == HOTKEY_ID)
            {
                if (IsVisible && WindowState != WindowState.Minimized)
                {
                    Hide();
                }
                else
                {
                    Show();
                    WindowState = WindowState.Normal;
                    Left = 0;
                    Top = 0;
                    Activate();
                }

                handled = true;
            }

            return IntPtr.Zero;
        }

        private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed)
            {
                try
                {
                    DragMove();
                }
                catch
                {
                }
            }
        }

        private void Mute_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button &&
                button.DataContext is ProcessAudioItem item)
            {
                item.ToggleMute();
            }
        }

        private void VolumeSlider_ValueChanged(
            object sender,
            RoutedPropertyChangedEventArgs<double> e)
        {
            if (sender is Slider slider &&
                slider.DataContext is ProcessAudioItem item)
            {
                item.Volume = slider.Value;
            }
        }

        private void RefreshAudioSessions()
        {
            if (_isRefreshing)
                return;

            _isRefreshing = true;
            Status = "Обновление аудиосессий...";

            try
            {
                ReleaseAudioResources();
                _processes.Clear();

                var groupedSessions = new Dictionary<int, List<AudioSessionControl>>();

                using var enumerator = new MMDeviceEnumerator();

                var devices = enumerator.EnumerateAudioEndPoints(
                    DataFlow.Render,
                    DeviceState.Active);

                for (int deviceIndex = 0; deviceIndex < devices.Count; deviceIndex++)
                {
                    MMDevice? device = null;
                    AudioSessionManager? manager = null;

                    try
                    {
                        device = devices[deviceIndex];
                        manager = device.AudioSessionManager;

                        var owner = new AudioDeviceOwner(device, manager);
                        _deviceOwners.Add(owner);

                        device = null;
                        manager = null;

                        var sessions = owner.Manager.Sessions;

                        for (int sessionIndex = 0;
                             sessionIndex < sessions.Count;
                             sessionIndex++)
                        {
                            AudioSessionControl? session = null;

                            try
                            {
                                session = sessions[sessionIndex];
                if (session.State.ToString() == "Expired")
                                {
                                    session.Dispose();
                                    continue;
                                }

                                int processId = unchecked((int)session.GetProcessID);

                                if (processId <= 0)
                                {
                                    session.Dispose();
                                    continue;
                                }

                                if (!groupedSessions.TryGetValue(
                                        processId,
                                        out var processSessions))
                                {
                                    processSessions = new List<AudioSessionControl>();
                                    groupedSessions.Add(processId, processSessions);
                                }

                                processSessions.Add(session);
                                session = null;
                            }
                            catch
                            {
                                session?.Dispose();
                            }
                        }
                    }
                    catch
                    {
                        manager?.Dispose();
                        device?.Dispose();
                    }
                }

                foreach (var pair in groupedSessions)
                {
                    try
                    {
                        var item = new ProcessAudioItem(
                            pair.Key,
                            pair.Value,
                            GetProcessName(pair.Key),
                            GetProcessIcon(pair.Key));

                        _processes.Add(item);
                    }
                    catch
                    {
                        foreach (var session in pair.Value)
                        {
                            session.Dispose();
                        }
                    }
                }

                OnPropertyChanged(nameof(ProcessCount));

                Status = _processes.Count == 0
                    ? "Нет активных аудиосессий"
                    : $"Найдено приложений: {_processes.Count}";
            }
            catch (Exception ex)
            {
                Status = "Ошибка аудиосистемы: " + ex.Message;
            }
            finally
            {
                _isRefreshing = false;
            }
        }

        private static string GetProcessName(int processId)
        {
            try
            {
                using var process = Process.GetProcessById(processId);

                string name = process.ProcessName;

                if (string.IsNullOrWhiteSpace(name))
                    return "Unknown";

                return name;
            }
            catch
            {
                return "Unknown";
            }
        }

        private static ImageSource GetProcessIcon(int processId)
        {
            try
            {
                using var process = Process.GetProcessById(processId);

                string? filePath = process.MainModule?.FileName;

                if (!string.IsNullOrWhiteSpace(filePath) &&
                    File.Exists(filePath))
                {
                    using System.Drawing.Icon? icon = System.Drawing.Icon.ExtractAssociatedIcon(filePath);

                    if (icon != null)
                        return ConvertIconToBitmapSource(icon);
                }
            }
            catch
            {
            }

            using System.Drawing.Icon fallbackIcon = System.Drawing.SystemIcons.Application;
            return ConvertIconToBitmapSource(fallbackIcon);
        }

        private static BitmapSource ConvertIconToBitmapSource(Icon icon)
        {
            using Bitmap bitmap = icon.ToBitmap();

            IntPtr hBitmap = bitmap.GetHbitmap();

            try
            {
                BitmapSource source = Imaging.CreateBitmapSourceFromHBitmap(
                    hBitmap,
                    IntPtr.Zero,
                    Int32Rect.Empty,
                    BitmapSizeOptions.FromEmptyOptions());

                source.Freeze();
                return source;
            }
            finally
            {
                DeleteObject(hBitmap);
            }
        }

        [DllImport("gdi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeleteObject(IntPtr hObject);

        private void ReleaseAudioResources()
        {
            foreach (var item in _processes)
            {
                item.Dispose();
            }

            _processes.Clear();

            foreach (var owner in _deviceOwners)
            {
                owner.Dispose();
            }

            _deviceOwners.Clear();

            OnPropertyChanged(nameof(ProcessCount));
        }

        private void OnPropertyChanged(string propertyName)
        {
            PropertyChanged?.Invoke(
                this,
                new PropertyChangedEventArgs(propertyName));
        }
    }

    public sealed class ProcessAudioItem : INotifyPropertyChanged, IDisposable
    {
        private readonly List<AudioSessionControl> _sessions;
        private double _volume;
        private bool _isMuted;
        private bool _disposed;

        public event PropertyChangedEventHandler? PropertyChanged;

        public int ProcessId { get; }

        public string Name { get; }

        public string ProcessIdText => $"PID {ProcessId}";

        public ImageSource Icon { get; }

        public double Volume
        {
            get => _volume;
            set
            {
                double newValue = Math.Clamp(value, 0, 100);

                if (Math.Abs(_volume - newValue) < 0.1)
                    return;

                _volume = newValue;
                SetSessionVolume((float)(newValue / 100.0));

                OnPropertyChanged(nameof(Volume));
            }
        }

        public bool IsMuted
        {
            get => _isMuted;
            set
            {
                if (_isMuted == value)
                    return;

                _isMuted = value;
                SetSessionMute(value);

                OnPropertyChanged(nameof(IsMuted));
                OnPropertyChanged(nameof(MuteGlyph));
            }
        }

        public string MuteGlyph => IsMuted ? "×" : "♪";

        public ProcessAudioItem(
            int processId,
            List<AudioSessionControl> sessions,
            string name,
            ImageSource icon)
        {
            ProcessId = processId;
            _sessions = sessions;
            Name = name;
            Icon = icon;

            ReadCurrentSessionState();
        }

        private void ReadCurrentSessionState()
        {
            if (_sessions.Count == 0)
            {
                _volume = 0;
                _isMuted = false;
                return;
            }

            double volumeSum = 0;
            int volumeCount = 0;
            bool allMuted = true;

            foreach (var session in _sessions)
            {
                try
                {
                    var simpleVolume = session.SimpleAudioVolume;

                    volumeSum += simpleVolume.Volume * 100.0;
                    volumeCount++;

                    if (!simpleVolume.Mute)
                        allMuted = false;
                }
                catch
                {
                }
            }

            _volume = volumeCount > 0
                ? volumeSum / volumeCount
                : 0;

            _isMuted = volumeCount > 0 && allMuted;
        }

        private void SetSessionVolume(float volume)
        {
            if (_disposed)
                return;

            foreach (var session in _sessions)
            {
                try
                {
                    session.SimpleAudioVolume.Volume = volume;
                }
                catch
                {
                }
            }
        }

        private void SetSessionMute(bool mute)
        {
            if (_disposed)
                return;

            foreach (var session in _sessions)
            {
                try
                {
                    session.SimpleAudioVolume.Mute = mute;
                }
                catch
                {
                }
            }
        }

        public void ToggleMute()
        {
            IsMuted = !IsMuted;
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;

            foreach (var session in _sessions)
            {
                try
                {
                    session.Dispose();
                }
                catch
                {
                }
            }

            _sessions.Clear();
        }

        private void OnPropertyChanged(string propertyName)
        {
            PropertyChanged?.Invoke(
                this,
                new PropertyChangedEventArgs(propertyName));
        }
    }

    internal sealed class AudioDeviceOwner : IDisposable
    {
        public MMDevice Device { get; }

        public AudioSessionManager Manager { get; }

        private bool _disposed;

        public AudioDeviceOwner(
            MMDevice device,
            AudioSessionManager manager)
        {
            Device = device;
            Manager = manager;
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;

            try
            {
                Manager.Dispose();
            }
            catch
            {
            }

            try
            {
                Device.Dispose();
            }
            catch
            {
            }
        }
    }
}













