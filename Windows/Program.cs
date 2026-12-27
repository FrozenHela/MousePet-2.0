using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Forms = System.Windows.Forms;
using Point = System.Drawing.Point;

internal sealed class InvisibleFullscreenProbe : Forms.Form
{
    protected override bool ShowWithoutActivation => true;
}

internal sealed class CatWindow : Window
{
    delegate IntPtr MouseProc(int code, IntPtr message, IntPtr data);
    [DllImport("user32")] static extern IntPtr SetWindowsHookEx(int type, MouseProc proc, IntPtr module, int thread);
    [DllImport("kernel32")] static extern IntPtr GetModuleHandle(string? name);
    [DllImport("user32")] static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);
    delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int obj, int child, uint thread, uint time);
    [DllImport("user32")] static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventProc proc, uint pid, uint tid, uint flags);
    [DllImport("user32")] static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32")] static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32")] static extern int SetWindowLong(IntPtr window, int index, int style);
    [DllImport("user32")] static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int w, int h, int flags);
    [DllImport("user32")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string? cls, string? name);
    [DllImport("user32")] static extern bool GetGUIThreadInfo(uint idThread, ref GuiThreadInfo info);

    [StructLayout(LayoutKind.Sequential)]
    struct GuiThreadInfo
    {
        public int cbSize;
        public uint flags;
        public IntPtr hwndActive, hwndFocus, hwndCapture, hwndMenuOwner, hwndMoveSize, hwndCaret;
        public System.Drawing.Rectangle rcCaret;
    }

    // The native build hides the yarn ball while Windows drags a file: the drag image window or an
    // OLE capture window tells us that a file drag is running.
    static bool ActiveFileDrag()
    {
        IntPtr drag = FindWindow("SysDragImage", null);
        if (drag != IntPtr.Zero && IsWindowVisible(drag)) return true;
        var info = new GuiThreadInfo { cbSize = Marshal.SizeOf(typeof(GuiThreadInfo)) };
        if (GetGUIThreadInfo(0, ref info) && info.hwndCapture != IntPtr.Zero)
        {
            var name = new StringBuilder(128);
            if (GetClassName(info.hwndCapture, name, name.Capacity) > 0)
            {
                string cls = name.ToString();
                if (cls == "CLIPBRDWNDCLASS" || cls == "OleMainThreadWndClass") return true;
            }
        }
        return false;
    }
    [DllImport("winmm")] static extern uint timeBeginPeriod(uint ms);
    [DllImport("winmm")] static extern uint timeEndPeriod(uint ms);
    [StructLayout(LayoutKind.Sequential)] struct NativeRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct MonitorInfo { public int size; public NativeRect monitor, work; public uint flags; }
    [DllImport("user32")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32")] static extern IntPtr GetShellWindow();
    [DllImport("user32")] static extern bool GetWindowRect(IntPtr window, out NativeRect rect);
    [DllImport("user32")] static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32")] static extern bool IsIconic(IntPtr window);
    [DllImport("user32")] static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr window, StringBuilder name, int max);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr window, StringBuilder text, int max);
    delegate IntPtr KeyProc(int code, IntPtr message, IntPtr data);
    [DllImport("user32")] static extern IntPtr SetWindowsHookEx(int type, KeyProc proc, IntPtr module, int thread);
    [StructLayout(LayoutKind.Sequential)] struct NativePoint { public int X, Y; }
    [DllImport("user32")] static extern IntPtr WindowFromPoint(NativePoint point);
    [DllImport("user32")] static extern IntPtr GetAncestor(IntPtr window, uint flags);
    [DllImport("user32")] static extern bool GetWindowBand(IntPtr window, out uint band);

    // Windows 10/11 shell surfaces (Start menu, search, taskbar, tray flyouts, notifications) live in a
    // higher window band than any normal or topmost app window can reach: even a WS_EX_TOPMOST window
    // stays underneath them. The OS still paints the system cursor above every band, so when the pointer
    // is over such a surface we swap the system cursor to the static fish icon instead.
    static bool IsHighBandWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        return GetWindowBand(hwnd, out uint band) && band > 1;
    }

    // True when the window directly under the screen point belongs to a higher-band system surface.
    static bool HighBandAt(Point p)
    {
        IntPtr child = WindowFromPoint(new NativePoint { X = p.X, Y = p.Y });
        if (child == IntPtr.Zero) return false;
        IntPtr root = GetAncestor(child, 2);
        return IsHighBandWindow(root == IntPtr.Zero ? child : root);
    }

    // A foreground window that covers its whole monitor and has no title bar is treated as fullscreen
    // (browsers' video fullscreen, media players, games). Desktop, taskbar and shell surfaces are excluded.
    static bool DetectFullscreen(IntPtr self)
    {
        IntPtr hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero || hwnd == self) return false;
        return IsFullscreenWindow(hwnd, self);
    }

    static bool IsFullscreenWindow(IntPtr hwnd, IntPtr self = default)
    {
        if (hwnd == IntPtr.Zero || hwnd == self || hwnd == GetShellWindow() || IsIconic(hwnd) || !IsWindowVisible(hwnd)) return false;
        var cls = new StringBuilder(128);
        GetClassName(hwnd, cls, cls.Capacity);
        switch (cls.ToString())
        {
            case "Progman": case "WorkerW": case "Shell_TrayWnd": case "Shell_SecondaryTrayWnd":
            case "MultitaskingViewFrame": case "ForegroundStaging": case "TaskListThumbnailWnd":
            case "Windows.UI.Core.CoreWindow":
                return false;
        }
        // Shell surfaces sit in a higher window band (e.g. the Start menu window covers the whole monitor);
        // they are system UI, not a fullscreen application, so they must never hide the overlay.
        if (IsHighBandWindow(hwnd)) return false;
        const int GWL_STYLE = -16, WS_CAPTION = 0x00C00000;
        if ((GetWindowLong(hwnd, GWL_STYLE) & WS_CAPTION) == WS_CAPTION) return false;
        if (!GetWindowRect(hwnd, out var rect)) return false;
        IntPtr monitor = MonitorFromWindow(hwnd, 2);
        var info = new MonitorInfo { size = Marshal.SizeOf<MonitorInfo>() };
        if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info)) return false;
        var m = info.monitor;
        return rect.Left <= m.Left + 1 && rect.Top <= m.Top + 1 && rect.Right >= m.Right - 1 && rect.Bottom >= m.Bottom - 1;
    }

    // CATCURSOR_DATA overrides the data directory so tests never touch the user's own settings.
    // Normal runs keep settings in the registry and the WebView2 cache in %TEMP% (deleted on exit),
    // so no folders are created next to the executable or under %LOCALAPPDATA%. --self-test runs in
    // the same isolated mode, writing its report files to the data directory and never to the registry.
    static readonly string? customData = Environment.GetEnvironmentVariable("CATCURSOR_DATA") is string cd && cd.Length > 0 ? cd : null;
    // CATCURSOR_SANDBOX runs the normal (registry + temp cache) path against a throwaway folder and
    // registry key, so the release behaviour can be exercised beside a running instance.
    static readonly string? sandbox = Environment.GetEnvironmentVariable("CATCURSOR_SANDBOX") is string sb && sb.Length > 0 ? sb : null;
    static readonly bool isolated = customData != null || Array.IndexOf(Environment.GetCommandLineArgs(), "--self-test") >= 0;
    static readonly string folder = customData ?? sandbox ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CatCursor");
    static readonly string settings = Path.Combine(folder, "preferences.txt");
    static readonly string skins = Path.Combine(folder, "skins");
    static readonly string wvFolder = isolated
        ? Path.Combine(Path.GetTempPath(), "MousePet-WV2-test-" + Environment.ProcessId)
        : Path.Combine(Path.GetTempPath(), "MousePet-WV2");
    static readonly bool diagOn = isolated || Environment.GetEnvironmentVariable("CATCURSOR_DIAG") == "1";
    static readonly string SettingsKey = sandbox != null ? @"Software\MousePetSandbox" : @"Software\MousePet";
    static string Signal(int pid) => @"Local\CatCursor.Active." + pid;
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string RunName = "CatCursor";
    static bool AutoStartEnabled()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(RunName) is string value && string.Equals(value.Trim('"'), Environment.ProcessPath, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }
    static bool SetAutoStart(bool on)
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey, true) ?? Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey);
            if (on) key.SetValue(RunName, "\"" + Environment.ProcessPath + "\"");
            else key.DeleteValue(RunName, false);
            return true;
        }
        catch { return false; }
    }
    readonly EventWaitHandle active = new(false, EventResetMode.ManualReset, Signal(Environment.ProcessId));
    readonly WebView2CompositionControl view = new() { DefaultBackgroundColor = Color.Transparent, IsHitTestVisible = false };
    readonly Forms.NotifyIcon tray = new();
    readonly Forms.ContextMenuStrip menu = new();
    // Cursor sampling runs on its own thread: the WPF dispatcher timer at Background
    // priority was starved by 144 Hz WebView rendering, delaying cursor updates to the cat.
    Thread? sampler;
    volatile bool sampling;
    readonly MouseProc callback;
    readonly bool test;
    IntPtr handle, hook, keyHook;
    KeyProc? keyProc;
    Rectangle bounds, work;
    Point? origin, previous;
    string coat = "black";
    int size = 78;
    int speed = 110;
    int distance = 1;
    bool fullscreenHide = true;
    int fpsCap = 60;
    string pointerStyle = "fish";
    // 拖动毛线球: hideFile = 拖动文件时隐藏, always = 始终显示, off = 关闭毛线球(仅伸爪推动)
    string yarnMode = "hideFile";
    bool captureHide = true;
    string catName = "";
    DateTime since = DateTime.Today;
    volatile bool hideAnimal, capturing;
    long captureHoldUntil;
    SkinManifest? customSkin;
    bool customActive;
    volatile bool paused, dragging, closing, fullscreenNow, highBand;
    volatile bool fileDragSeen;
    double pageScale = 1;
    bool ready, drawn;
    Process? guard;
    FishCursor? fish;
    WinEventProc? winEventCallback;
    IntPtr winEventForeground, winEventShow;
    readonly ManualResetEventSlim fishReady = new(false);
    volatile string? fishError;
    DispatcherTimer? cursorTimer;
    volatile bool snapshotPending;
    long lastSnapshotRequest;
    bool pageComposite;
    PawState pawState = PawState.Idle;
    PawState pawShown = PawState.Idle;
    long pawStateStart, pawStateUntil;
    int pawFrame;
    long waitFrameAt;
    float waitPhase;

    [STAThread]
    static int Main(string[] args)
    {
        if (args is ["--restore"]) return Laser.Restore() ? 0 : 1;
        if (args is ["--cursor-check"]) return CursorCheck();
        if (args is ["--paw-test"]) return PawTest();
        if (args.Length > 0 && args[0] == "--autostart")
        {
            string mode = args.Length > 1 ? args[1] : "status";
            return mode switch { "on" => SetAutoStart(true) ? 0 : 1, "off" => SetAutoStart(false) ? 0 : 1, _ => AutoStartEnabled() ? 0 : 3 };
        }
        if (args is ["--guard", var id])
        {
            int pid = int.Parse(id);
            try
            {
                using var signal = EventWaitHandle.OpenExisting(Signal(pid));
                using var parent = Process.GetProcessById(pid);
                using var started = EventWaitHandle.OpenExisting(Signal(pid) + ".Ready");
                started.Set();
                parent.WaitForExit();
                if (signal.WaitOne(0)) Laser.Restore();
                return 0;
            }
            catch { return 1; }
        }
        bool selfTest = args is ["--self-test"];
        // Self-test uses its own mutex so it can run while the user's instance is open.
        string mutexName = selfTest ? @"Local\CatCursor.Windows.SelfTest" : sandbox != null ? @"Local\CatCursor.Windows.Sandbox" : @"Local\CatCursor.Windows";
        using var mutex = new Mutex(true, mutexName, out bool first);
        if (!first) return 2;
        if (isolated) Directory.CreateDirectory(folder);
        var app = new Application();
        var window = new CatWindow(selfTest);
        app.DispatcherUnhandledException += (_, e) => { e.Handled = true; window.Fail(e.Exception.ToString()); };
        timeBeginPeriod(1);
        try { return app.Run(window); }
        finally
        {
            window.Restore();
            timeEndPeriod(1);
            CleanupTempData();
        }
    }

    // The guard restores the user's cursor when the app dies. It is the same executable started with
    // --guard, so no second copy of the file is ever written to disk.
    Process StartGuard()
    {
        string self = Environment.ProcessPath ?? "";
        return Process.Start(new ProcessStartInfo(self, "--guard " + Environment.ProcessId) { UseShellExecute = false })!;
    }

    // WebView2 needs a writable profile folder; ours sits in %TEMP% and is removed when the app exits.
    static void CleanupTempData()
    {
        for (int attempt = 0; attempt < 8; attempt++)
        {
            try
            {
                if (!Directory.Exists(wvFolder)) return;
                Directory.Delete(wvFolder, true);
                return;
            }
            catch { Thread.Sleep(150); }
        }
    }

    // Builds before 1.6.1 wrote a copy of the executable, extracted cursors, logs and a WebView2 cache
    // into %LOCALAPPDATA%\CatCursor. Settings have been migrated to the registry by now, so those
    // leftovers are removed once; anything still in use by another instance is left alone.
    static void CleanupLegacyData()
    {
        if (isolated) return;
        try { if (File.Exists(Path.Combine(folder, "MousePetGuard.exe"))) File.Delete(Path.Combine(folder, "MousePetGuard.exe")); } catch { }
        foreach (string dir in new[] { Path.Combine(folder, "WebView2"), Path.Combine(folder, "cursors"), Path.Combine(folder, "cursorcheck"), Path.Combine(folder, "pawtest") })
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        foreach (string name in new[] { "preferences.txt", "diag.log", "cursorcheck.log", "test.log", "yarn.txt", "speed.txt", "fps.txt", "fps_limits.txt", "pack.txt", "portrait.txt", "probe.txt", "credits.txt" })
            try { string p = Path.Combine(folder, name); if (File.Exists(p)) File.Delete(p); } catch { }
        try { if (Directory.Exists(skins) && Directory.GetFiles(skins, "*", SearchOption.AllDirectories).Length == 0) Directory.Delete(skins, true); } catch { }
        try { if (Directory.Exists(folder) && Directory.GetFileSystemEntries(folder).Length == 0) Directory.Delete(folder); } catch { }
    }

    // Dumps the cursor slots that Windows is showing right now, so the pointer can be verified
    // without a human looking at the screen: the original arrow, the text caret, the busy spinner
    // and the hand. This proves that the paw really replaced them and really got restored.
    static int CursorCheck()
    {
        var lines = new List<string>();
        string outDir = Path.Combine(folder, "cursorcheck");
        Directory.CreateDirectory(outDir);
        foreach (int id in new[] { 32512, 32513, 32514, 32649 })
            lines.Add(Laser.DrawCursorSlot(id, Path.Combine(outDir, "slot_" + id + ".png")));
        // The user's own scheme is the reference: when the live arrow matches it, the pointer on
        // screen is the one the user had, not a leftover of a run that died.
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Control Panel\Cursors");
            string arrow = key?.GetValue("Arrow") as string ?? "";
            if (arrow.Length > 0 && File.Exists(arrow))
            {
                lines.Add(Laser.DrawCursorFile(arrow, Path.Combine(outDir, "scheme_arrow.png")));
                byte[] live = Laser.PaintedSlotPixels(32512);
                byte[] own = Laser.PaintedFilePixels(arrow);
                bool same = live.Length > 0 && live.Length == own.Length;
                if (same)
                    for (int i = 0; i < live.Length; i++)
                        if (live[i] != own[i]) { same = false; break; }
                lines.Add("当前箭头 == 你自己的方案箭头: " + (same ? "是（指针没丢）" : "否（系统里还是替换光标）"));
            }
            else lines.Add("系统方案里没有可读的自定义箭头文件");
        }
        catch (Exception ex) { lines.Add("方案对照失败: " + ex.Message); }
        File.WriteAllLines(Path.Combine(folder, "cursorcheck.log"), lines);
        foreach (string line in lines) Console.WriteLine(line);
        return 0;
    }

    // Renders every paw state, installs the paw cursor and reads the system cursor back, so the
    // paw pipeline can be checked without a human looking at the screen.
    static int PawTest()
    {
        var lines = new List<string>();
        string outDir = Path.Combine(folder, "pawtest");
        Directory.CreateDirectory(outDir);
        float scale = Laser.CursorScale;
        lines.Add("系统指针尺寸=" + Laser.CursorSize + " 缩放=" + scale);
        foreach (PawState state in new[] { PawState.Idle, PawState.Scroll, PawState.PressLeft, PawState.PressRight, PawState.Typing, PawState.Busy })
        {
            using var bmp = FishArt.RenderPaw(scale, state, 0.35f);
            string name = state + ".png";
            bmp.Save(Path.Combine(outDir, name), ImageFormat.Png);
            int visible = 0;
            for (int y = 0; y < bmp.Height; y++)
                for (int x = 0; x < bmp.Width; x++)
                    if (bmp.GetPixel(x, y).A > 8) visible++;
            lines.Add(state + ": " + bmp.Width + "x" + bmp.Height + " 可见像素=" + visible + " -> " + name);
        }
        // The original scheme is captured before the paw is installed.
        var ids = new List<int>();
        for (int i = 32512; i <= 32530; i++) ids.Add(i);
        for (int i = 32638; i <= 32662; i++) ids.Add(i);
        lines.Add(Laser.DumpCursorGrid(Path.Combine(outDir, "cursor_grid_before.png"), ids.ToArray()));
        try { Laser.ApplyPaw(); lines.Add("ApplyPaw 成功 mode=" + Laser.Mode + " err=" + Laser.PawError); }
        catch (Exception ex) { lines.Add("ApplyPaw 失败: " + ex); }
        // The busy slot carries its own spinning paw.
        Laser.ApplyWaitSlot(FishArt.RenderPaw(Laser.CursorScale, PawState.Busy, 0.25f));
        lines.Add(Laser.DumpCursor(32514, Path.Combine(outDir, "sys_wait.png")));
        lines.Add(Laser.DumpCursor(32512, Path.Combine(outDir, "sys_arrow.png")));
        lines.Add(Laser.DumpCursor(32513, Path.Combine(outDir, "sys_ibeam.png")));
        lines.Add(Laser.DumpCursor(32649, Path.Combine(outDir, "sys_hand.png")));
        lines.Add(Laser.DumpCursorGrid(Path.Combine(outDir, "cursor_grid_after.png"), ids.ToArray()));
        File.WriteAllLines(Path.Combine(folder, "pawtest.log"), lines);
        Laser.Restore();
        return 0;
    }

    CatWindow(bool test)
    {
        this.test = test;
        callback = Mouse;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = System.Windows.Media.Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = ShowActivated = Focusable = false;
        Content = view;
        Width = Height = 300;
        SourceInitialized += (_, _) => {
            handle = new WindowInteropHelper(this).Handle;
            // WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW
            SetWindowLong(handle, -20, GetWindowLong(handle, -20) | 0x080000A0);
            Position(Forms.Cursor.Position);
        };
        Loaded += Start;
        Closing += (_, _) => {
            closing = true;
            sampling = false;
            cursorTimer?.Stop();
            fish?.SetSuspended(true);
            fish?.SetAnimated(false);
            if (hook != IntPtr.Zero) UnhookWindowsHookEx(hook);
            if (keyHook != IntPtr.Zero) UnhookWindowsHookEx(keyHook);
            if (winEventForeground != IntPtr.Zero) UnhookWinEvent(winEventForeground);
            if (winEventShow != IntPtr.Zero) UnhookWinEvent(winEventShow);
            Restore();
            tray.Dispose();
            menu.Dispose();
            view.Dispose();
        };
    }

    void Restore()
    {
        if (active.WaitOne(0) && Laser.Restore()) active.Reset();
    }


    void Fail(string error)
    {
        if (closing) return;
        Restore();
        if (test) File.WriteAllText(Path.Combine(folder, "test.log"), error);
        else MessageBox.Show(error, "MousePet");
        Application.Current.Shutdown(1);
    }

    static string Script(string name)
    {
        using var reader = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream(name + ".js")!);
        return "<script>" + reader.ReadToEnd() + "</script>";
    }

    // Short trace of the pointer style handling; only written for tests or when CATCURSOR_DIAG=1.
    static void Diag(string message)
    {
        if (!diagOn) return;
        try
        {
            string path = Path.Combine(folder, "diag.log");
            var info = new FileInfo(path);
            if (info.Exists && info.Length > 512 * 1024) File.Delete(path);
            File.AppendAllText(path, DateTime.Now.ToString("HH:mm:ss.fff") + " " + message + Environment.NewLine);
        }
        catch { }
    }

    // Normal runs read settings from HKCU\Software\MousePet and write nothing to disk. The isolated
    // test folder keeps its preferences.txt, and a file left by an older build is read once so
    // existing choices carry over.
    static string[]? ReadSettingLines()
    {
        if (isolated)
        {
            try { return File.Exists(settings) ? File.ReadAllLines(settings) : null; } catch { return null; }
        }
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(SettingsKey);
            if (key?.GetValue("settings") is string saved && saved.Length > 0) return saved.Split('\n');
        }
        catch { }
        try
        {
            string legacy = Path.Combine(folder, "preferences.txt");
            if (File.Exists(legacy)) return File.ReadAllLines(legacy);
        }
        catch { }
        return null;
    }

    void LoadSettings()
    {
        coat = "black";
        size = 78;
        speed = 110;
        distance = 1;
        fullscreenHide = true;
        fpsCap = 0;   // auto: the native build refreshes at the monitor rate
        pointerStyle = "fish";
        yarnMode = "hideFile";
        captureHide = true;
        catName = "";
        since = DateTime.Today;
        bool useCustom = false;
        try
        {
            string[]? saved = ReadSettingLines();
            if (saved != null)
            {
                if (saved.Length == 2 && !saved[0].Contains('=') && int.TryParse(saved[1].Trim(), out int legacy) && legacy is 55 or 78 or 116)
                {
                    // Legacy two-line format: coat, size.
                    string legacyCoat = saved[0].Trim(); coat = legacyCoat is "orange" or "calico" or "ragdoll" or "tabby" or "siamese" or "abyssinian" or "wolf" or "goose" ? legacyCoat : "black";
                    size = legacy;
                }
                else
                {
                    foreach (string line in saved)
                    {
                        int eq = line.IndexOf('=');
                        if (eq <= 0) continue;
                        string key = line[..eq].Trim(), value = line[(eq + 1)..].Trim();
                        switch (key)
                        {
                            case "coat": coat = value is "orange" or "calico" or "ragdoll" or "tabby" or "siamese" or "abyssinian" or "wolf" or "goose" ? value : "black"; break;
                            case "size": if (int.TryParse(value, out int s) && s is 55 or 78 or 116) size = s; break;
                            case "speed": if (int.TryParse(value, out int sp)) speed = sp switch { 60 or 110 or 200 or 320 or 1500 => sp, 640 => 1500, _ => speed }; break;
                            case "distance": if (int.TryParse(value, out int ds) && ds is >= 1 and <= 6) distance = ds; break;
                            case "skin": useCustom = value == "custom"; break;
                            case "fullscreen": fullscreenHide = value != "show"; break;
                            case "fps": if (int.TryParse(value, out int fr) && fr is 0 or 30 or 60 or 120) fpsCap = fr; break;
                            case "pointer": pointerStyle = value is "paw" or "arrow" or "pack" ? value : "fish"; break;
                            case "yarn": yarnMode = value is "always" or "off" ? value : "hideFile"; break;
                            case "capture": captureHide = value != "show"; break;
                            case "name": catName = value.Length > 12 ? value[..12] : value; break;
                            case "since": if (DateTime.TryParse(value, out DateTime dt)) since = dt; break;
                        }
                    }
                }
            }
        }
        catch { }
        customSkin = SkinStore.Load(folder);
        customActive = useCustom && customSkin != null;
        // Without a stored start date, count from the day the data folder was created.
        try
        {
            var created = Directory.GetCreationTime(folder);
            if (created > DateTime.Today) created = DateTime.Today;
            if (created.Year > 2000 && created < since) since = created.Date;
        }
        catch { }
    }

    void SaveSettings()
    {
        string[] lines =
        {
            "coat=" + coat,
            "size=" + size,
            "speed=" + speed,
            "distance=" + distance,
            "skin=" + (customActive && customSkin != null ? "custom" : "builtin"),
            "fullscreen=" + (fullscreenHide ? "hide" : "show"),
            "fps=" + fpsCap,
            "pointer=" + pointerStyle,
            "yarn=" + yarnMode,
            "capture=" + (captureHide ? "hide" : "show"),
            "name=" + catName,
            "since=" + since.ToString("yyyy-MM-dd")
        };
        if (isolated)
        {
            try { Directory.CreateDirectory(folder); File.WriteAllLines(settings, lines); } catch { }
            return;
        }
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(SettingsKey);
            key.SetValue("settings", string.Join("\n", lines));
        }
        catch { }
    }

    string BuildPage()
    {
        object? skin = customActive && customSkin != null ? SkinStore.ToClient(folder, customSkin) : null;
        string json = JsonSerializer.Serialize(skin);
        return """
            <!doctype html><meta charset="utf-8">
            <meta http-equiv="Content-Security-Policy" content="default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; img-src data: https://skins.catcursor.invalid">
            <style>body{margin:0;overflow:hidden}canvas{position:absolute;pointer-events:none}#cat{width:300px;height:300px}#yarnBack,#yarnFront{left:0;top:0;width:100%;height:100%}</style>
            <canvas id="yarnBack"></canvas>
            <canvas id="cat"></canvas>
            <canvas id="yarnFront"></canvas>
            <script>
            window.webkit = {messageHandlers:{status:{postMessage: m => chrome.webview.postMessage(m)}}};
            window.addEventListener('resize', () => chrome.webview.postMessage('resize ' + devicePixelRatio));
            window.chrome.webview.addEventListener('message', e => {
                if (e.data === 'stop') stopCat();
                else if (e.data === 'cursor') snapshotCursor();
                else if (e.data === 'dual') setCursorOnly(true);
                else if (e.data === 'single') setCursorOnly(false);
                else input(...e.data);
            });
            </script>
            """ + "<script>window.CAT_SKIN = " + json + ";</script>"
            + Script("cat") + Script("yarn") + Script("pet") + Script("goose2d_assets") + Script("goose2d") + Script("biprig") + Script("goose3d") + Script("desktop");
    }

    async void Start(object sender, RoutedEventArgs args)
    {
        LoadSettings();
        SaveSettings();
        CleanupLegacyData();
        tray.Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
        UpdateTrayText();
        tray.ContextMenuStrip = menu;
        tray.DoubleClick += (_, _) => Toggle();
        tray.Visible = true;
        BuildMenu();
        var envOptions = new CoreWebView2EnvironmentOptions("--disable-background-timer-throttling --disable-renderer-backgrounding --disable-backgrounding-occluded-windows --disable-features=CalculateNativeWinOcclusion");
        var env = await CoreWebView2Environment.CreateAsync(null, wvFolder, envOptions);
        if (closing) return;
        await view.EnsureCoreWebView2Async(env);
        if (closing) return;
        var web = view.CoreWebView2;
        web.Settings.AreDevToolsEnabled = web.Settings.AreDefaultContextMenusEnabled = false;
        web.ProcessFailed += (_, e) => Fail("WebView2 运行异常 " + e.ProcessFailedKind);
        web.WebMessageReceived += (_, e) => Status(e.TryGetWebMessageAsString());
        // Only custom skins carried over from an older install need the virtual host; ordinary runs
        // never create the folder.
        if (customActive && customSkin != null) EnsureSkinHost(web);
        web.NavigateToString(BuildPage());
    }

    bool skinHost;
    void EnsureSkinHost(CoreWebView2 web)
    {
        if (skinHost) return;
        Directory.CreateDirectory(skins);
        web.SetVirtualHostNameToFolderMapping("skins.catcursor.invalid", skins, CoreWebView2HostResourceAccessKind.Allow);
        skinHost = true;
    }

    void Reload()
    {
        if (!ready || closing) return;
        drawn = false;
        previous = null;
        view.CoreWebView2.NavigateToString(BuildPage());
    }

    void Status(string message)
    {
        if (closing) return;
        if (message.StartsWith("ready"))
        {
            ReadScale(message);
            if (ready)
            {
                // Page reloaded after a settings change; hooks and the guard process are already running.
                previous = null;
                if (!paused && !hideAnimal && !FullscreenHiding) Move(Forms.Cursor.Position);
                return;
            }
            ready = true;
            if (test) { Test(); return; }
            using var started = new EventWaitHandle(false, EventResetMode.ManualReset, Signal(Environment.ProcessId) + ".Ready");
            guard = StartGuard();
            guard.Exited += (_, _) => Dispatcher.BeginInvoke(() => Fail("指针恢复进程已退出"));
            guard.EnableRaisingEvents = true;
            if (!started.WaitOne(5000)) { Fail("指针恢复进程启动超时"); return; }
            fish = new FishCursor();
            fish.Prepare();
            InstallWinEvents();
            hook = SetWindowsHookEx(14, callback, GetModuleHandle(null), 0);
            if (hook == IntPtr.Zero) { Fail("无法监听鼠标"); return; }
            keyProc = Key;
            keyHook = SetWindowsHookEx(13, keyProc, GetModuleHandle(null), 0);
            StartSampler();
            if (!fishReady.Wait(3000)) { Fail("小鱼指针窗口启动超时"); return; }
            if (closing) return;
            if (fishError != null) { Fail("小鱼指针初始化失败：" + fishError); return; }
            cursorTimer = new DispatcherTimer(DispatcherPriority.Send) { Interval = TimeSpan.FromMilliseconds(50) };
            cursorTimer.Tick += (_, _) => CursorTimerTick();
            cursorTimer.Start();
            if (!paused) Move(Forms.Cursor.Position);
            // A previous run may have died together with its guard, which would leave a replaced
            // cursor behind (an invisible one in fish mode). Start from the user's own scheme and
            // apply the wanted style on top of it, so the pointer is never lost.
            Laser.Restore();
            Apply();
        }
        else if (message.StartsWith("resize"))
        {
            // The window size or DPI scale changed (monitor switch); refresh coordinates without restarting the cat.
            ReadScale(message);
            if (ready && previous is Point last && !paused && !hideAnimal && !Blocking) Send(last, "");
        }
        else if (message == "drawn")
        {
            drawn = true;
            if (!test && !paused && guard != null && !guard.HasExited) Apply();
        }
        else if (message.StartsWith("cursnap ")) { snapshotPending = false; HandleCursorSnapshot(message[8..]); }
        else if (message.StartsWith("fps ")) UpdateTrayText(message);
        else Fail(message);
    }

    // WebView2 scales CSS pixels by the page's own devicePixelRatio. Under Windows custom display scaling
    // (e.g. 110%) WPF reports 96 DPI to this process while the page still uses 1.1, so conversions must
    // follow the page, not VisualTreeHelper.GetDpi; otherwise pointers and the thread drift off the cursor.
    void ReadScale(string message)
    {
        int space = message.IndexOf(' ');
        if (space > 0 && double.TryParse(message[(space + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture, out double s) && s > 0.1 && s < 10)
            pageScale = s;
    }

    void Apply()
    {
        if (test) return;
        if (guard == null || guard.HasExited) throw new Exception("指针恢复进程未就绪");
        active.Set();
        fish?.SetSuspended(paused);
        fish?.SetDrag(dragging);
        string why = "";
        try
        {
            if (CaptureHiding)
            {
                // While a screenshot or screen recording is running the pet must not appear in the capture:
                // hide the overlay and give the user back their own system cursor.
                fish?.SetAnimated(false);
                Laser.Restore();
                why = "capture";
            }
            else if (FullscreenHiding)
            {
                fish?.SetAnimated(false);
                Laser.ApplyStatic();
                why = "fullscreen";
            }
            else if (!paused && highBand)
            {
                // Higher-band shell surfaces (Start menu, taskbar, flyouts) cannot be covered by any topmost
                // window, so the pointer falls back to the system cursor, which Windows draws above every band.
                fish?.SetAnimated(false);
                if (pointerStyle == "paw") Laser.ApplyPaw();
                else if (pointerStyle == "arrow") Laser.Restore();
                else Laser.ApplyStatic();
                why = "highband";
            }
            else
            {
                switch (pointerStyle)
                {
                    case "paw":
                        fish?.SetAnimated(false);
                        Laser.ApplyPaw();
                        break;
                    case "pack":
                        fish?.SetAnimated(false);
                        Laser.ApplyCursorPack();
                        if (Laser.PackError.Length > 0) Diag("指针包缺失: " + Laser.PackError);
                        break;
                    case "arrow":
                        fish?.SetAnimated(false);
                        Laser.Restore();
                        break;
                    default:
                        fish?.SetAnimated(!paused);
                        Laser.ApplyTransparent();
                        break;
                }
                why = "normal";
            }
        }
        catch (Exception ex)
        {
            Diag("Apply 失败: " + ex);
            throw;
        }
        Diag("Apply " + why + " 样式=" + pointerStyle + " mode=" + Laser.Mode + " pawErr=" + Laser.PawError);
    }

    // Called when the pointer enters/leaves a higher-band system surface. The overlay keeps running and
    // following the pointer underneath so it reappears in place as soon as the pointer leaves.
    void SetHighBand(bool on)
    {
        if (highBand == on || closing) return;
        highBand = on;
        if (!paused && drawn && guard != null && !guard.HasExited) Apply();
        SyncCompositeMode();
        if (!on)
        {
            RaiseTopmost();
            if (!paused && !hideAnimal && ready && !Blocking)
            {
                previous = null;
                Move(Forms.Cursor.Position);
            }
        }
    }

    // While the pointer is over a higher-band shell surface, the page hides the animal from the overlay
    // (which sits behind that surface) and instead hands cropped frames to the host, which composites the
    // animal + animated fish into the system cursor bitmap: the OS draws the cursor above every window band.
    void SyncCompositeMode()
    {
        bool want = highBand && !CaptureHiding && pointerStyle != "arrow" && !paused && !hideAnimal && !closing && !test && !FullscreenHiding && ready && drawn;
        if (want == pageComposite) return;
        pageComposite = want;
        snapshotPending = false;
        if (view.CoreWebView2 != null) view.CoreWebView2.PostWebMessageAsString(want ? "dual" : "single");
    }

    void CursorTimerTick()
    {
        if (closing || test) return;
        SyncCompositeMode();
        UpdatePawAnimation();
        if (!pageComposite || !highBand || paused || hideAnimal || FullscreenHiding) return;
        if (view.CoreWebView2 == null || guard == null || guard.HasExited) return;
        long now = Environment.TickCount64;
        if (snapshotPending && now - lastSnapshotRequest < 600) return;
        snapshotPending = true;
        lastSnapshotRequest = now;
        view.CoreWebView2.PostWebMessageAsString("cursor");
    }

    // The paw pointer is animated on the system cursor: a press, a scroll, typing and the busy state.
    void SetPawAnim(PawState state, int duration)
    {
        if (pointerStyle != "paw" || closing) return;
        Diag("猫爪动画 " + state);
        pawState = state;
        pawStateStart = Environment.TickCount64;
        pawStateUntil = pawStateStart + duration;
        pawFrame = 0;
    }

    void UpdatePawAnimation()
    {
        if (pointerStyle != "paw" || closing || highBand || CaptureHiding) return;
        long now = Environment.TickCount64;
        if (pawState != PawState.Idle && now >= pawStateUntil) pawState = PawState.Idle;
        // The busy slot always carries a slowly spinning paw, so an application that asks for the
        // standard spinner shows the cat instead.
        if (now - waitFrameAt >= 90)
        {
            waitFrameAt = now;
            waitPhase += 0.09f;
            if (waitPhase >= 1f) waitPhase -= 1f;
            try { Laser.ApplyWaitSlot(FishArt.RenderPaw(Laser.CursorScale, PawState.Busy, waitPhase)); }
            catch (Exception ex) { Diag("加载槽位失败 " + ex.Message); }
        }
        PawState target = pawState;
        if (target == PawState.Idle && Laser.QueryPointer(out CursorRole role) && role == CursorRole.Busy)
            target = PawState.Busy;
        if (target == PawState.Idle)
        {
            if (pawShown != PawState.Idle) { Laser.ApplyPaw(); pawShown = PawState.Idle; Diag("猫爪回到静止 err=" + Laser.PawError); }
            return;
        }
        switch (target)
        {
            case PawState.Scroll:
                pawFrame = (pawFrame + 1) % 6;
                Laser.ApplyPawFrame(FishArt.RenderPaw(Laser.CursorScale, PawState.Scroll, pawFrame / 6f));
                break;
            case PawState.Busy:
                pawFrame = (pawFrame + 1) % 8;
                Laser.ApplyPawFrame(FishArt.RenderPaw(Laser.CursorScale, PawState.Busy, pawFrame / 8f));
                break;
            case PawState.Typing:
                pawFrame = (pawFrame + 1) % 4;
                Laser.ApplyPawFrame(FishArt.RenderPaw(Laser.CursorScale, PawState.Typing, pawFrame / 4f));
                break;
            default:
                float phase = (float)Math.Clamp((now - pawStateStart) / (double)Math.Max(1, pawStateUntil - pawStateStart), 0, 1);
                Laser.ApplyPawFrame(FishArt.RenderPaw(Laser.CursorScale, target, phase));
                break;
        }
        if (pawShown != target) Diag("猫爪动画帧 " + target + " mode=" + Laser.Mode + " err=" + Laser.PawError);
        pawShown = target;
    }

    void HandleCursorSnapshot(string json)
    {
        if (!highBand || paused || hideAnimal || closing || test || FullscreenHiding || !pageComposite) return;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.TryGetProperty("empty", out var empty) && empty.GetBoolean())
            {
                if (fish?.Frames != null) Laser.ApplyStatic();
                return;
            }
            int w = root.GetProperty("w").GetInt32();
            int h = root.GetProperty("h").GetInt32();
            int x = root.GetProperty("x").GetInt32();
            int y = root.GetProperty("y").GetInt32();
            string data = root.GetProperty("png").GetString() ?? "";
            int comma = data.IndexOf(',');
            if (comma < 0) return;
            byte[] png = Convert.FromBase64String(data[(comma + 1)..]);
            BuildCompositeCursor(png, w, h, x, y);
        }
        catch { /* keep the static fish cursor on any malformed frame */ }
    }

    void BuildCompositeCursor(byte[] png, int aw, int ah, int ax, int ay)
    {
        var set = fish?.Frames;
        if (set == null || aw <= 0 || ah <= 0 || aw > 1400 || ah > 1400) return;
        Bitmap? paw = pointerStyle == "paw" ? Laser.PawImage : null;
        int gw = paw != null ? paw.Width : set.Width;
        int gh = paw != null ? paw.Height : set.Height;
        int ghx = paw != null ? Laser.PawHotX : set.HotX;
        int ghy = paw != null ? Laser.PawHotY : set.HotY;
        // The pointer glyph sits at the hotspot; the animal frame at its offset relative to the pointer.
        int minX = Math.Min(-ghx, ax), minY = Math.Min(-ghy, ay);
        int maxX = Math.Max(gw - ghx, ax + aw), maxY = Math.Max(gh - ghy, ay + ah);
        int W = maxX - minX, H = maxY - minY;
        // A far-away animal would blow the cursor up to a huge bitmap; shrink it towards the pointer.
        const int maxComposite = 512;
        if (W > maxComposite || H > maxComposite)
        {
            double factor = Math.Min((double)maxComposite / Math.Max(W, 1), (double)maxComposite / Math.Max(H, 1));
            if (factor > 1) factor = 1;
            ax = (int)Math.Round(ax * factor);
            ay = (int)Math.Round(ay * factor);
            aw = Math.Max(1, (int)Math.Round(aw * factor));
            ah = Math.Max(1, (int)Math.Round(ah * factor));
            minX = Math.Min(-ghx, ax); minY = Math.Min(-ghy, ay);
            maxX = Math.Max(gw - ghx, ax + aw); maxY = Math.Max(gh - ghy, ay + ah);
            W = maxX - minX; H = maxY - minY;
        }
        if (W <= 0 || H <= 0 || W > 1024 || H > 1024) return;
        byte[]? framePixels = null;
        if (paw == null)
        {
            var state = dragging ? FishState.Swim : FishState.Normal;
            var frames = set.Get(state);
            framePixels = frames.Length > 0 ? frames[(int)(Environment.TickCount64 / FishArt.FrameMs) % frames.Length] : null;
        }
        using var comp = new Bitmap(W, H, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(comp))
        {
            g.Clear(Color.Transparent);
            g.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceOver;
            if (paw != null) g.DrawImageUnscaled(paw, -ghx - minX, -ghy - minY);
            else if (framePixels != null)
            {
                using var fb = BitmapFromPixels(set.Width, set.Height, framePixels);
                g.DrawImageUnscaled(fb, -ghx - minX, -ghy - minY);
            }
            using var ms = new MemoryStream(png);
            using var ab = new Bitmap(ms);
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear;
            g.DrawImage(ab, new Rectangle(ax - minX, ay - minY, aw, ah));
        }
        Laser.ApplyComposite(comp, -minX, -minY);
    }

    static Bitmap BitmapFromPixels(int w, int h, byte[] pixels)
    {
        var bmp = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
        var d = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
        try
        {
            for (int y = 0; y < h; y++) Marshal.Copy(pixels, y * w * 4, d.Scan0 + y * d.Stride, w * 4);
        }
        finally { bmp.UnlockBits(d); }
        return bmp;
    }

    // 置顶：把动物覆盖窗和鱼形指针重新提到所有窗口/菜单/弹窗之上（点击穿透不受影响）。
    void RaiseTopmost()
    {
        if (closing || test || handle == IntPtr.Zero) return;
        if (IsVisible) SetWindowPos(handle, new IntPtr(-1), 0, 0, 0, 0, 0x0013); // HWND_TOPMOST | NOMOVE | NOSIZE | NOACTIVATE
        fish?.NotifyTopmost();
    }

    void InstallWinEvents()
    {
        if (test) return;
        winEventCallback = (hook, ev, hwnd, obj, child, thread, time) => {
            fish?.NotifyTopmost();
            if (handle != IntPtr.Zero) Dispatcher.BeginInvoke(DispatcherPriority.Send, () => RaiseTopmost());
        };
        // Keep overlay and fish above menus, popups, tooltips and other topmost surfaces that appear later.
        winEventForeground = SetWinEventHook(0x0003, 0x0003, IntPtr.Zero, winEventCallback, 0, 0, 0x0002);
        winEventShow = SetWinEventHook(0x8000, 0x8000, IntPtr.Zero, winEventCallback, 0, 0, 0x0002);
    }

    string CoatName() => coat switch
    {
        "orange" => "橘猫", "calico" => "三花猫", "ragdoll" => "布偶猫", "tabby" => "狸花猫",
        "siamese" => "暹罗猫", "abyssinian" => "阿比西尼亚猫", "wolf" => "小蓝咪",
        "goose" => "翻翻鹅", _ => "黑猫"
    };

    string CompanionLabel()
    {
        int days = Math.Max(1, (DateTime.Today - since.Date).Days + 1);
        string who = catName.Length > 0 ? CoatName() + "「" + catName + "」" : CoatName();
        return who + " 已陪伴 " + days + " 天";
    }

    void UpdateTrayText(string? detail = null)
    {
        string text = "MousePet · " + CompanionLabel();
        if (!string.IsNullOrEmpty(detail)) text += " · " + detail;
        if (text.Length > 63) text = text[..63];
        tray.Text = text;
    }

    void BuildMenu()
    {
        menu.Items.Clear();
        menu.Items.Add(new Forms.ToolStripMenuItem(CompanionLabel()) { Enabled = false });
        var nameItem = new Forms.ToolStripMenuItem("自定义猫名…");
        nameItem.Click += (_, _) => {
            using var dialog = new NameDialog(catName);
            if (dialog.ShowDialog() == Forms.DialogResult.OK)
            {
                catName = dialog.Value;
                SaveSettings();
                BuildMenu();
                UpdateTrayText();
            }
        };
        menu.Items.Add(nameItem);
        menu.Items.Add(new Forms.ToolStripSeparator());
        void Choice(string text, string c, int s, bool selected)
        {
            var item = new Forms.ToolStripMenuItem(text) { Checked = selected };
            item.Click += (_, _) => {
                bool wasCustom = customActive, coatChanged = coat != c;
                coat = c;
                size = s;
                if (wasCustom && coatChanged)
                {
                    customActive = false;
                    SaveSettings();
                    BuildMenu();
                    Reload();
                    return;
                }
                SaveSettings();
                BuildMenu();
                if (ready && !paused && !hideAnimal) Send(Forms.Cursor.Position, "");
            };
            menu.Items.Add(item);
        }
        Choice("黑猫", "black", size, coat == "black" && !customActive);
        Choice("橘猫", "orange", size, coat == "orange" && !customActive);
        Choice("三花猫", "calico", size, coat == "calico" && !customActive);
        Choice("布偶猫", "ragdoll", size, coat == "ragdoll" && !customActive);
        Choice("狸花猫", "tabby", size, coat == "tabby" && !customActive);
        Choice("暹罗猫", "siamese", size, coat == "siamese" && !customActive);
        Choice("阿比西尼亚猫", "abyssinian", size, coat == "abyssinian" && !customActive);
        Choice("小蓝咪", "wolf", size, coat == "wolf" && !customActive);
        Choice("翻翻鹅", "goose", size, coat == "goose" && !customActive);
        menu.Items.Add(new Forms.ToolStripSeparator());
        foreach (var (text, s) in new[] { ("小", 55), ("中", 78), ("大", 116) })
            Choice(text, coat, s, size == s);
        menu.Items.Add(new Forms.ToolStripSeparator());

        var speedMenu = new Forms.ToolStripMenuItem("跟随速度");
        foreach (var (text, s) in new[] { ("很慢", 60), ("慢（默认）", 110), ("适中", 200), ("快", 320), ("极快", 1500) })
        {
            var item = new Forms.ToolStripMenuItem(text) { Checked = speed == s };
            item.Click += (_, _) => {
                speed = s;
                SaveSettings();
                BuildMenu();
                if (ready && !paused && !hideAnimal) Send(Forms.Cursor.Position, "");
            };
            speedMenu.DropDownItems.Add(item);
        }
        menu.Items.Add(speedMenu);

        var distMenu = new Forms.ToolStripMenuItem("距离鼠标");
        for (int lv = 1; lv <= 6; lv++)
        {
            int level = lv;
            var item = new Forms.ToolStripMenuItem(level + "档") { Checked = distance == level };
            item.Click += (_, _) => {
                distance = level;
                SaveSettings();
                BuildMenu();
                if (ready && !paused && !hideAnimal) Send(Forms.Cursor.Position, "");
            };
            distMenu.DropDownItems.Add(item);
        }
        menu.Items.Add(distMenu);

        var fpsMenu = new Forms.ToolStripMenuItem("帧率上限");
        foreach (var (text, f) in new[] { ("自动高刷 (推荐)", 0), ("60 FPS (低占用)", 60), ("30 FPS (极省电)", 30) })
        {
            var item = new Forms.ToolStripMenuItem(text) { Checked = fpsCap == f };
            item.Click += (_, _) => {
                fpsCap = f;
                SaveSettings();
                BuildMenu();
                if (ready && !paused && !hideAnimal) Send(Forms.Cursor.Position, "");
            };
            fpsMenu.DropDownItems.Add(item);
        }
        menu.Items.Add(fpsMenu);

        var pointerMenu = new Forms.ToolStripMenuItem("指针样式");
        foreach (var (text, key) in new[] { ("小鱼（动画）", "fish"), ("猫爪", "paw"), ("原来的红点指针 (1.5.4.4)", "pack"), ("系统箭头", "arrow") })
        {
            var item = new Forms.ToolStripMenuItem(text) { Checked = pointerStyle == key };
            item.Click += (_, _) => {
                pointerStyle = key;
                SaveSettings();
                BuildMenu();
                if (!paused && drawn && guard != null && !guard.HasExited) Apply();
                if (ready && !paused && !hideAnimal) Send(Forms.Cursor.Position, "");
            };
            pointerMenu.DropDownItems.Add(item);
        }
        menu.Items.Add(pointerMenu);

        var yarnMenu = new Forms.ToolStripMenuItem("拖动毛线球");
        foreach (var (text, key) in new[] { ("拖动文件时隐藏 (推荐)", "hideFile"), ("始终显示", "always"), ("关闭毛线球 (仅伸爪推动)", "off") })
        {
            var item = new Forms.ToolStripMenuItem(text) { Checked = yarnMode == key };
            item.Click += (_, _) => {
                yarnMode = key;
                SaveSettings();
                BuildMenu();
                if (ready && !paused && !hideAnimal) Send(Forms.Cursor.Position, "");
            };
            yarnMenu.DropDownItems.Add(item);
        }
        menu.Items.Add(yarnMenu);

        menu.Items.Add(new Forms.ToolStripSeparator());
        var animalItem = new Forms.ToolStripMenuItem(hideAnimal ? "显示动物" : "隐藏动物（保留鼠标指针）") { Checked = hideAnimal };
        animalItem.Click += (_, _) => ToggleAnimal();
        menu.Items.Add(animalItem);
        menu.Items.Add(paused ? "恢复动物光标" : "暂停并恢复系统指针", null, (_, _) => Toggle());
        var fullscreenItem = new Forms.ToolStripMenuItem("全屏时全部隐藏") { Checked = fullscreenHide };
        fullscreenItem.Click += (_, _) => ToggleFullscreenHide();
        menu.Items.Add(fullscreenItem);
        var captureItem = new Forms.ToolStripMenuItem("截图/录屏时隐藏") { Checked = captureHide };
        captureItem.Click += (_, _) => {
            captureHide = !captureHide;
            SaveSettings();
            BuildMenu();
            if (!paused && drawn && guard != null && !guard.HasExited) Apply();
            ApplyOverlayVisibility();
        };
        menu.Items.Add(captureItem);
        var autoStart = new Forms.ToolStripMenuItem("开机自启") { Checked = AutoStartEnabled() };
        autoStart.Click += (_, _) => {
            if (!SetAutoStart(!autoStart.Checked)) MessageBox.Show("无法修改开机自启设置", "MousePet");
            BuildMenu();
        };
        menu.Items.Add(autoStart);
        // A folded list, so the credits stay out of the way until they are asked for.
        var moreMenu = new Forms.ToolStripMenuItem("更多");
        moreMenu.DropDownItems.Add("致谢与许可…", null, (_, _) => ShowCredits());
        menu.Items.Add(moreMenu);
        menu.Items.Add("还原系统指针（修复光标）", null, (_, _) => {
            pointerStyle = "arrow";
            dragging = false;
            origin = null;
            fish?.SetDrag(false);
            fish?.SetAnimated(false);
            SaveSettings();
            BuildMenu();
            if (!paused && drawn && guard != null && !guard.HasExited) Apply();
            else Laser.Restore();
            Diag("手动还原系统指针");
        });
        menu.Items.Add("退出", null, (_, _) => Close());
    }

    // The credits sheet next to the executable, with the embedded copy as the fallback.
    static string CreditsText()
    {
        try
        {
            string file = Path.Combine(AppContext.BaseDirectory, "致谢表.txt");
            if (File.Exists(file)) return File.ReadAllText(file);
        }
        catch { }
        try
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("credits.txt");
            if (stream != null)
            {
                using var reader = new StreamReader(stream);
                return reader.ReadToEnd();
            }
        }
        catch { }
        return "小软件制作感谢↓↓↓\r\n原作者：X @bitan_builds\r\n开源作者：小黑盒 @F-16C\r\n更多的猫咪提供以及更好的优化参考：小黑盒 @砂狼白子\r\n软件统合以及优化：bilibili/抖音 @拾一粒豌豆\r\n                            小黑盒  @哪里有翻翻鹅";
    }

    void ShowCredits()
    {
        try
        {
            using var box = new CreditsBox("致谢", CreditsText());
            box.ShowDialog();
        }
        catch (Exception ex) { Diag("致谢弹窗失败: " + ex.Message); }
    }

    // The credits card: a beige oval with a few pink cat paws and orange goose prints, a leafy
    // vine along the top and sides, and a little tiled floor along the bottom.
    class CreditsBox : Forms.Form
    {
        const int CardW = 640, CardH = 450;
        static readonly Color Cream = Color.FromArgb(0xFA, 0xF1, 0xE2);
        static readonly Color Beige = Color.FromArgb(0xF7, 0xEA, 0xD0);
        static readonly Color Rim = Color.FromArgb(0xD4, 0xAF, 0x7E);
        static readonly Color Ink = Color.FromArgb(0x5D, 0x43, 0x31);
        readonly string credits;
        readonly Forms.TextBox view;
        readonly Forms.Button copyButton;
        readonly Rectangle closeRect = new Rectangle(CardW - 68, 40, 30, 30);
        Point dragOffset;
        bool dragging;

        public CreditsBox(string title, string text)
        {
            credits = text;
            Text = title;
            FormBorderStyle = Forms.FormBorderStyle.None;
            StartPosition = Forms.FormStartPosition.CenterScreen;
            ClientSize = new System.Drawing.Size(CardW, CardH);
            ShowInTaskbar = false;
            DoubleBuffered = true;
            BackColor = Cream;
            KeyPreview = true;
            view = new Forms.TextBox
            {
                Multiline = true,
                ReadOnly = true,
                BorderStyle = Forms.BorderStyle.None,
                BackColor = Beige,
                ForeColor = Ink,
                Font = new Font("Microsoft YaHei UI", 10f),
                Text = text,
                TextAlign = Forms.HorizontalAlignment.Center,
                TabStop = false
            };
            view.SetBounds(110, 104, CardW - 220, 196);
            copyButton = new Forms.Button
            {
                Text = "复制致谢",
                FlatStyle = Forms.FlatStyle.Flat,
                BackColor = Color.FromArgb(0xF4, 0xB8, 0xC4),
                ForeColor = Color.FromArgb(0x6B, 0x45, 0x33),
                Font = new Font("Microsoft YaHei UI", 10f, System.Drawing.FontStyle.Bold),
                Cursor = Forms.Cursors.Hand,
                TabStop = false
            };
            copyButton.FlatAppearance.BorderSize = 0;
            copyButton.FlatAppearance.MouseOverBackColor = Color.FromArgb(0xF7, 0xC8, 0xD2);
            copyButton.FlatAppearance.MouseDownBackColor = Color.FromArgb(0xEC, 0xA6, 0xB5);
            copyButton.SetBounds(CardW / 2 - 78, CardH - 122, 156, 38);
            copyButton.Click += (_, _) => {
                try { Forms.Clipboard.SetText(credits); copyButton.Text = "已复制 ✓"; } catch { }
            };
            Controls.Add(view);
            Controls.Add(copyButton);
            KeyDown += (_, e) => { if (e.KeyCode == Forms.Keys.Escape) Close(); };
            MouseDown += (_, e) => {
                if (e.Button != Forms.MouseButtons.Left) return;
                if (closeRect.Contains(e.Location)) { Close(); return; }
                dragging = true;
                var p = PointToScreen(e.Location);
                dragOffset = new Point(p.X - Left, p.Y - Top);
            };
            MouseMove += (_, e) => {
                if (!dragging) return;
                var p = PointToScreen(e.Location);
                Location = new Point(p.X - dragOffset.X, p.Y - dragOffset.Y);
            };
            MouseUp += (_, _) => dragging = false;
        }

        protected override void OnPaint(Forms.PaintEventArgs e)
        {
            PaintCard(e.Graphics, CardW, CardH);
        }

        internal Bitmap RenderPreview()
        {
            var bmp = new Bitmap(CardW, CardH, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp)) PaintCard(g, CardW, CardH);
            return bmp;
        }

        void PaintCard(Graphics g, int w, int h)
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            g.Clear(Cream);
            var oval = new RectangleF(14, 12, w - 28, h - 24);
            using var card = new System.Drawing.Drawing2D.GraphicsPath();
            card.AddEllipse(oval);
            using (var fill = new SolidBrush(Beige)) g.FillPath(fill, card);
            // Everything below stays inside the oval card.
            var baseState = g.Save();
            g.SetClip(card);
            PaintTiles(g, w, h);
            // Kept in the side margins so the opaque text box in the real dialog never covers them.
            PaintPaw(g, 94, 150, -16f, 1f);
            PaintPaw(g, 96, 258, 14f, 1f);
            PaintPaw(g, 548, 150, 18f, 1f);
            PaintGoose(g, 94, 206, 12f, 1f);
            PaintGoose(g, 548, 240, -14f, 1f);
            PaintGoose(g, 468, h - 120, -10f, 0.96f);
            g.Restore(baseState);
            using (var rim = new Pen(Rim, 3.2f)) g.DrawPath(rim, card);
            var inner = RectangleF.Inflate(oval, -7, -7);
            using (var soft = new Pen(Color.FromArgb(110, 0xE2, 0xC3, 0x98), 1.1f)) g.DrawEllipse(soft, inner);
            // Leafy vines along the top border and up both sides, with two tiny flowers on top.
            float cx = oval.X + oval.Width / 2, cy = oval.Y + oval.Height / 2;
            float rx = oval.Width / 2 - 4, ry = oval.Height / 2 - 4;
            Vine(g, cx, cy, rx, ry, 201, 339, true);
            Vine(g, cx, cy, rx, ry, 140, 203, false);
            Vine(g, cx, cy, rx, ry, 337, 400, false);
            // Title
            using (var titleFont = new Font("Microsoft YaHei UI", 15.5f, System.Drawing.FontStyle.Bold))
            using (var ink = new SolidBrush(Color.FromArgb(0x8B, 0x5E, 0x3C)))
            using (var centered = new StringFormat { Alignment = StringAlignment.Center })
                g.DrawString("致 谢", titleFont, ink, new PointF(cx, 44), centered);
            // Credits text (the real dialog covers this with a selectable text box).
            using (var body = new Font("Microsoft YaHei UI", 10f))
            using (var ink = new SolidBrush(Ink))
            using (var centered = new StringFormat { Alignment = StringAlignment.Center })
            {
                float y = 108;
                foreach (string line in credits.Replace("\r", "").Split('\n'))
                {
                    g.DrawString(line, body, ink, new PointF(cx, y), centered);
                    y += 24.5f;
                }
            }
            // Button pill and the round close button.
            var pill = new RectangleF(w / 2f - 78, h - 122, 156, 38);
            using (var path = RoundedRect(pill, 19))
            using (var fill = new SolidBrush(Color.FromArgb(0xF4, 0xB8, 0xC4))) g.FillPath(fill, path);
            using (var label = new Font("Microsoft YaHei UI", 10f, System.Drawing.FontStyle.Bold))
            using (var ink = new SolidBrush(Color.FromArgb(0x6B, 0x45, 0x33)))
            using (var centered = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                g.DrawString("复制致谢", label, ink, pill, centered);
            using (var fill = new SolidBrush(Color.FromArgb(0xF3, 0xBB, 0xC6))) g.FillEllipse(fill, closeRect);
            using (var cross = new Pen(Color.FromArgb(0x8A, 0x5E, 0x48), 2.2f))
            {
                float x0 = closeRect.Left + 9, x1 = closeRect.Right - 9, y0 = closeRect.Top + 9, y1 = closeRect.Bottom - 9;
                g.DrawLine(cross, x0, y0, x1, y1);
                g.DrawLine(cross, x1, y0, x0, y1);
            }
        }

        // A row of little staggered floor tiles hugging the bottom border of the oval.
        static void PaintTiles(Graphics g, int w, int h)
        {
            int top = h - 72;
            using (var floor = new SolidBrush(Color.FromArgb(0xEF, 0xDB, 0xBB))) g.FillRectangle(floor, 0, top, w, h - top);
            using (var edge = new Pen(Color.FromArgb(0xD8, 0xB6, 0x88), 1.4f)) g.DrawLine(edge, 0, top, w, top);
            Color[] tiles =
            {
                Color.FromArgb(0xF6, 0xE7, 0xCF), Color.FromArgb(0xEB, 0xD1, 0xAC),
                Color.FromArgb(0xE3, 0xC4, 0x9B), Color.FromArgb(0xF2, 0xDD, 0xC0)
            };
            int tw = 42, th = 24, gap = 5;
            for (int row = 0; row < 2; row++)
            {
                int y = top + 8 + row * (th + gap);
                int off = row == 0 ? 0 : -(tw + gap) / 2;
                for (int x = off - tw; x < w + tw; x += tw + gap)
                {
                    using var path = RoundedRect(new RectangleF(x, y, tw, th), 6);
                    using var fill = new SolidBrush(tiles[(Math.Abs(x / (tw + gap)) + row * 2) % tiles.Length]);
                    g.FillPath(fill, path);
                    using var line = new Pen(Color.FromArgb(0xD4, 0xB0, 0x82), 1f);
                    g.DrawPath(line, path);
                }
            }
        }

        static System.Drawing.Drawing2D.GraphicsPath RoundedRect(RectangleF r, float radius)
        {
            float d = radius * 2;
            var path = new System.Drawing.Drawing2D.GraphicsPath();
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        static void PaintPaw(Graphics g, float x, float y, float angleDeg, float scale)
        {
            var state = g.Save();
            g.TranslateTransform(x, y);
            g.RotateTransform(angleDeg);
            g.ScaleTransform(scale, scale);
            using var pink = new SolidBrush(Color.FromArgb(170, 0xF2, 0xA3, 0xB8));
            g.FillEllipse(pink, -7.5f, -1f, 15f, 12f);
            float[] tx = { -8.6f, -3.1f, 3.1f, 8.6f }, ty = { -5.4f, -9.6f, -9.6f, -5.4f };
            for (int i = 0; i < 4; i++) g.FillEllipse(pink, tx[i] - 3.1f, ty[i] - 3.6f, 6.2f, 7.2f);
            g.Restore(state);
        }

        // A webbed goose footprint: three fanned toes and a small heel pad in goose orange.
        static void PaintGoose(Graphics g, float x, float y, float angleDeg, float scale)
        {
            var state = g.Save();
            g.TranslateTransform(x, y);
            g.RotateTransform(angleDeg);
            g.ScaleTransform(scale, scale);
            using var orange = new SolidBrush(Color.FromArgb(175, 0xEC, 0x96, 0x46));
            g.FillEllipse(orange, -3.4f, 1.5f, 6.8f, 6.6f);
            (float ax, float ay, float deg)[] toes = { (-6.4f, 0f, -26f), (0f, -3.2f, 0f), (6.4f, 0f, 26f) };
            foreach (var toe in toes)
            {
                var s = g.Save();
                g.TranslateTransform(toe.ax, toe.ay);
                g.RotateTransform(toe.deg);
                g.FillEllipse(orange, -3.2f, -14.5f, 6.4f, 15.5f);
                g.Restore(s);
            }
            g.Restore(state);
        }

        static void Vine(Graphics g, float cx, float cy, float rx, float ry, float a0, float a1, bool flowers)
        {
            int n = Math.Max(8, (int)(Math.Abs(a1 - a0) / 4f));
            var pts = new PointF[n + 1];
            for (int i = 0; i <= n; i++)
            {
                float t = a0 + (a1 - a0) * i / n;
                double rad = t * Math.PI / 180;
                float wob = (float)Math.Sin(i * 1.15f) * 2.2f;
                pts[i] = new PointF(cx + (rx + wob) * (float)Math.Cos(rad), cy + (ry + wob) * (float)Math.Sin(rad));
            }
            using (var stem = new Pen(Color.FromArgb(0x93, 0xB6, 0x77), 2.6f)
            {
                StartCap = System.Drawing.Drawing2D.LineCap.Round,
                EndCap = System.Drawing.Drawing2D.LineCap.Round,
                LineJoin = System.Drawing.Drawing2D.LineJoin.Round
            }) g.DrawCurve(stem, pts, 0.35f);
            int every = Math.Max(2, n / 6);
            int leaf = 0;
            for (int i = every; i < n; i += every, leaf++)
            {
                var p = pts[i];
                var q = pts[Math.Min(n, i + 1)];
                float ang = (float)(Math.Atan2(q.Y - p.Y, q.X - p.X) * 180 / Math.PI);
                PaintLeaf(g, p.X, p.Y, ang + (leaf % 2 == 0 ? -52 : 52), leaf % 2 == 0 ? 1f : 0.86f);
            }
            if (flowers)
                foreach (int i in new[] { n / 3, (2 * n) / 3 }) PaintFlower(g, pts[i].X, pts[i].Y, 6.4f);
        }

        static void PaintLeaf(Graphics g, float x, float y, float angleDeg, float scale)
        {
            var state = g.Save();
            g.TranslateTransform(x, y);
            g.RotateTransform(angleDeg);
            float lw = 19 * scale, lh = 9 * scale;
            using (var fill = new SolidBrush(Color.FromArgb(0xA6, 0xC9, 0x88))) g.FillEllipse(fill, -lw * .15f, -lh / 2, lw, lh);
            using (var vein = new Pen(Color.FromArgb(0x7C, 0xA0, 0x62), 1.1f)) g.DrawLine(vein, 0, 0, lw * .82f, 0);
            g.Restore(state);
        }

        static void PaintFlower(Graphics g, float x, float y, float r)
        {
            using (var pink = new SolidBrush(Color.FromArgb(0xF7, 0xB8, 0xC8)))
                for (int k = 0; k < 5; k++)
                {
                    double a = k * Math.PI * 2 / 5;
                    float px = x + (float)Math.Cos(a) * r * .78f, py = y + (float)Math.Sin(a) * r * .78f;
                    g.FillEllipse(pink, px - r * .6f, py - r * .6f, r * 1.2f, r * 1.2f);
                }
            using var gold = new SolidBrush(Color.FromArgb(0xF6, 0xCF, 0x6B));
            g.FillEllipse(gold, x - r * .4f, y - r * .4f, r * .8f, r * .8f);
        }
    }

    void OpenSkinDialog()
    {
        var dialog = new SkinSettings(folder, customSkin);
        if (dialog.ShowDialog() != true || dialog.Result == null) return;
        customSkin = dialog.Result;
        customActive = true;
        SaveSettings();
        BuildMenu();
        if (ready && view.CoreWebView2 != null) EnsureSkinHost(view.CoreWebView2);
        Reload();
    }

    void StartSampler()
    {
        sampling = true;
        sampler = new Thread(() =>
        {
            try
            {
                fish?.InitWindow();
                fishReady.Set();
                var last = new Point(int.MinValue, int.MinValue);
                long nextFullscreen = 0, nextTopmost = 0, nextBand = 0, nextCapture = 0;
                while (sampling)
                {
                    var p = Forms.Cursor.Position;
                    // Only forward real movement; polling a held button every 4 ms flooded the UI queue.
                    if (p != last)
                    {
                        last = p;
                        // Send priority is processed ahead of WPF's Render work, so updates are not queued behind frames.
                        Dispatcher.BeginInvoke(DispatcherPriority.Send, () => { if (!paused && !hideAnimal && !closing && !Blocking) Move(p); });
                    }
                    // The fish pointer is driven right here on the sampling thread: no dispatcher or
                    // WebView2 queue sits between the mouse position and the drawn fish.
                    fish?.Tick(p);
                    fish?.Pump();
                    long now = Environment.TickCount64;
                    if (!test && now >= nextBand)
                    {
                        // Poll what sits under the pointer: Start menu/taskbar/shell flyouts live in a higher
                        // window band that no topmost window can cover, so the system cursor switches to a
                        // static fish icon while the pointer is over them.
                        nextBand = now + 20;
                        bool band = HighBandAt(p);
                        if (band != highBand) Dispatcher.BeginInvoke(DispatcherPriority.Send, () => SetHighBand(band));
                    }
                    if (!test && now >= nextTopmost)
                    {
                        nextTopmost = now + 200;
                        Dispatcher.BeginInvoke(DispatcherPriority.Send, () => RaiseTopmost());
                    }
                    if (!test && now >= nextFullscreen)
                    {
                        nextFullscreen = now + 250;
                        bool full = DetectFullscreen(handle);
                        Dispatcher.BeginInvoke(DispatcherPriority.Send, () => SetFullscreen(full));
                    }
                    if (!test && now >= nextCapture)
                    {
                        nextCapture = now + 250;
                        bool shot = Environment.TickCount64 < captureHoldUntil || DetectCapture(handle);
                        Dispatcher.BeginInvoke(DispatcherPriority.Send, () => SetCapture(shot));
                    }
                    Thread.Sleep(4);
                }
            }
            catch (Exception ex)
            {
                fishError = ex.Message;
                fishReady.Set();
                Dispatcher.BeginInvoke(DispatcherPriority.Send, () => Fail("小鱼指针运行失败：" + ex.Message));
            }
            finally
            {
                fish?.DisposeWindow();
            }
        }) { IsBackground = true, Name = "cursor-sampler" };
        sampler.Start();
    }

    bool FullscreenHiding => fullscreenHide && fullscreenNow && !paused && !test;
    bool CaptureHiding => captureHide && capturing && !paused && !test;
    // While either of these is active the overlay is hidden, so pointer input must not drive the animal.
    bool Blocking => FullscreenHiding || CaptureHiding;

    void ApplyOverlayVisibility()
    {
        if (closing) return;
        if (paused || hideAnimal || (fullscreenHide && fullscreenNow) || CaptureHiding)
        {
            if (IsVisible) Hide();
            return;
        }
        if (IsVisible) return;
        Show();
        RaiseTopmost();
        if (ready)
        {
            previous = null;
            Move(Forms.Cursor.Position);
            if (!test && drawn && guard != null && !guard.HasExited) Apply();
        }
    }

    void SetFullscreen(bool on)
    {
        if (fullscreenNow == on || closing) return;
        bool wasHiding = FullscreenHiding;
        fullscreenNow = on;
        if (FullscreenHiding != wasHiding)
        {
            if (FullscreenHiding)
            {
                dragging = false;
                origin = null;
                fish?.SetDrag(false);
            }
            if (!paused && drawn) Apply();
        }
        ApplyOverlayVisibility();
    }

    void ToggleFullscreenHide()
    {
        if (test) return;
        bool wasHiding = FullscreenHiding;
        fullscreenHide = !fullscreenHide;
        SaveSettings();
        BuildMenu();
        if (paused) return;
        fullscreenNow = DetectFullscreen(handle);
        if (FullscreenHiding && !wasHiding)
        {
            dragging = false;
            origin = null;
            fish?.SetDrag(false);
        }
        if (drawn && guard != null && !guard.HasExited) Apply();
        ApplyOverlayVisibility();
    }

    void ToggleAnimal()
    {
        if (test) return;
        hideAnimal = !hideAnimal;
        if (hideAnimal)
        {
            dragging = false;
            origin = null;
            fish?.SetDrag(false);
        }
        BuildMenu();
        ApplyOverlayVisibility();
        if (!hideAnimal && !paused && ready)
        {
            previous = null;
            Move(Forms.Cursor.Position);
            if (drawn && guard != null && !guard.HasExited) Apply();
        }
    }

    void Toggle()
    {
        if (test) return;
        paused = !paused;
        dragging = false;
        previous = origin = null;
        fish?.SetDrag(false);
        if (paused)
        {
            fish?.SetSuspended(true);
            fish?.SetAnimated(false);
            Restore();
            if (ready) view.CoreWebView2.PostWebMessageAsString("stop");
        }
        else
        {
            fish?.SetSuspended(false);
            if (FullscreenHiding && drawn && guard != null && !guard.HasExited) Apply();
        }
        ApplyOverlayVisibility();
        BuildMenu();
    }

    IntPtr Mouse(int code, IntPtr msg, IntPtr data)
    {
        if (code >= 0 && !paused && !hideAnimal && !closing && (int)msg != 0x200)
        {
            var point = Marshal.PtrToStructure<Point>(data);
            int delta = Marshal.ReadInt32(data, 8) >> 16;
            int kind = (int)msg;
            Dispatcher.BeginInvoke(() => {
                if (paused || hideAnimal || closing || Blocking) return;
                switch (kind)
                {
                    case 0x201: origin = point; Send(point, "left"); SetPawAnim(PawState.PressLeft, 260); break;
                    case 0x202: ReleaseBall(point); break;
                    case 0x204: Send(point, "right"); SetPawAnim(PawState.PressRight, 260); break;
                    case 0x207: Send(point, "both"); break;
                    case 0x20A: Send(point, "scroll", 0, -delta); SetPawAnim(PawState.Scroll, 700); break;
                    case 0x20E: Send(point, "scroll", delta, 0); SetPawAnim(PawState.Scroll, 700); break;
                }
            });
        }
        return CallNextHookEx(IntPtr.Zero, code, msg, data);
    }

    // PrintScreen copies the whole screen without showing a window, so the pet has to step aside for a moment.
    IntPtr Key(int code, IntPtr msg, IntPtr data)
    {
        if (code >= 0 && (int)msg == 0x0100)
        {
            int vk = Marshal.ReadInt32(data) & 0xFF;
            if (vk == 0x2E) captureHoldUntil = Environment.TickCount64 + 1500;
            else if (vk == 0x08 || vk == 0x0D || vk == 0x20 || (vk >= 0x21 && vk <= 0x7E))
                SetPawAnim(PawState.Typing, 1400);
        }
        return CallNextHookEx(IntPtr.Zero, code, msg, data);
    }

    // Screenshot and screen-recording tools would capture the pet; those windows live in the foreground.
    static bool DetectCapture(IntPtr self)
    {
        IntPtr hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero || hwnd == self) return false;
        var cls = new StringBuilder(128);
        GetClassName(hwnd, cls, cls.Capacity);
        if (cls.ToString() == "ScreenClippingHost") return true;
        GetWindowThreadProcessId(hwnd, out uint pid);
        string process = "";
        try { process = Process.GetProcessById((int)pid).ProcessName; } catch { }
        switch (process)
        {
            case "SnippingTool": case "ScreenClippingHost": case "GameBar": case "GameBarPresenceWriter": case "XboxGameBar":
                return true;
        }
        var title = new StringBuilder(256);
        GetWindowText(hwnd, title, title.Capacity);
        string text = title.ToString();
        return text.Contains("截图工具") || text.Contains("Snipping Tool") || text.Contains("屏幕录制") || text.Contains("Game Bar");
    }

    void SetCapture(bool on)
    {
        if (capturing == on || closing) return;
        capturing = on;
        if (!paused && drawn && guard != null && !guard.HasExited) Apply();
        ApplyOverlayVisibility();
    }

    void ReleaseBall(Point p)
    {
        origin = null;
        fileDragSeen = false;
        if (!dragging) return;
        dragging = false;
        fish?.SetDrag(false);
        Send(p, "drop");
    }

    void Move(Point p)
    {
        if (origin is Point start)
        {
            if (GetAsyncKeyState(1) >= 0) ReleaseBall(p);
            else if (!dragging && Math.Pow(p.X-start.X,2) + Math.Pow(p.Y-start.Y,2) >= 100)
            {
                // The native build waits past the OS drag threshold, so a real file drag still wins.
                if (yarnMode == "hideFile" && ActiveFileDrag())
                {
                    Send(p, "filepush");
                    return;
                }
                dragging = true;
                fish?.SetDrag(true);
                Send(p, "drag");
            }
            else if (dragging && yarnMode == "hideFile" && !fileDragSeen && ActiveFileDrag())
            {
                // A file drag started after the yarn appeared: swap to the paw-push pose seamlessly.
                fileDragSeen = true;
                Send(p, "filepush");
            }
        }
        if (previous != p) Send(p, "");
    }

    // The overlay always covers the whole working area, so the cat can follow the pointer anywhere,
    // the selection thread can span the screen and nothing ever resizes or jumps on wake.
    void Position(Point p)
    {
        // Stay inside the working area so the topmost overlay never covers the taskbar:
        // even a click-through topmost window over the taskbar can break taskbar clicks.
        var screen = Forms.Screen.FromPoint(p).WorkingArea;
        if (screen == work && bounds == work) return;
        work = screen;
        bounds = work;
        SetWindowPos(handle, new IntPtr(-1), bounds.X, bounds.Y, bounds.Width, bounds.Height, 0x10);
    }

    void Send(Point p, string action, int dx = 0, int dy = 0)
    {
        Position(p);
        previous = p;
        double sx = pageScale, sy = sx;
        double? anchorX = null, anchorY = null;
        if (origin is Point anchor)
        {
            anchorX = (anchor.X - work.X) / sx;
            anchorY = (anchor.Y - work.Y) / sy;
        }
        // Positions are sent in virtual working-area CSS pixels; the page also receives the current
        // window origin and virtual size so it can draw correctly inside the small resting window.
        view.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new object?[] {
            (p.X-work.X)/sx, (p.Y-work.Y)/sy,
            coat, size/100.0, action, dx, dy, speed, distance, anchorX, anchorY,
            (bounds.X-work.X)/sx, (bounds.Y-work.Y)/sy, work.Width/sx, work.Height/sy, fpsCap, yarnMode }));
    }

    async void Test()
    {
        bool custom = customActive && customSkin != null;
        using (var dialog = new NameDialog("测试"))
        {
            if (dialog.Value != "测试") throw new Exception("名字对话框异常");
        }
        string fishLog = await FishTest();
        var p = new Point(bounds.X + bounds.Width/2, bounds.Y + bounds.Height/2);
        foreach (string action in new[] { "", "left", "right", "both", "scroll", "drag", "", "drop" })
        {
            p.Offset(10, 5);
            if (action == "drag") origin = new Point(p.X - 40, p.Y - 10);
            Send(p, action, 0, 120);
            await System.Threading.Tasks.Task.Delay(180);
            if (action == "drag")
            {
                await System.Threading.Tasks.Task.Delay(220);
                string yarnState = await view.CoreWebView2.ExecuteScriptAsync("window.__yarnDiag ? JSON.stringify(window.__yarnDiag()) : 'none'");
                File.WriteAllText(Path.Combine(folder, "yarn.txt"), yarnState);
            }
            if (closing) return;
            if (action == "drop") origin = null;
        }
        string follow = await view.CoreWebView2.ExecuteScriptAsync("CatController.TUNE.follow");
        if (follow != speed.ToString()) throw new Exception("follow speed mismatch " + follow + " != " + speed);
        string result;
        if (custom)
        {
            result = await view.CoreWebView2.ExecuteScriptAsync(
                "(() => { const s = window.PetSprite && PetSprite.stats(); return !!s && s.loaded > 0 && s.drawn > 0; })()");
            if (result != "true") throw new Exception("skin render failed " + result + " " + await view.CoreWebView2.ExecuteScriptAsync("JSON.stringify(window.PetSprite ? PetSprite.stats() : null)"));
        }
        else
        {
            result = await view.CoreWebView2.ExecuteScriptAsync(
                "[innerWidth,innerHeight,devicePixelRatio,typeof CatController === 'object' && ctx.getImageData(0,0,canvas.width,canvas.height).data.some(v=>v)]");
            if (!drawn || !result.EndsWith("true]")) throw new Exception(result);
        }
        // Applying a skin or style reloads the page in place; it must keep drawing without restarting hooks.
        Reload();
        // The page decodes its sprite layers before the first frame; wait for the drawn signal instead of a fixed delay.
        for (int i = 0; i < 60 && !drawn && !closing; i++) await System.Threading.Tasks.Task.Delay(100);
        if (closing) return;
        string reloaded = custom
            ? await view.CoreWebView2.ExecuteScriptAsync("(() => { const s = window.PetSprite && PetSprite.stats(); return !!s && s.loaded > 0 && s.drawn > 0; })()")
            : await view.CoreWebView2.ExecuteScriptAsync("typeof CatController === 'object' && ctx.getImageData(0,0,canvas.width,canvas.height).data.some(v=>v)");
        if (!drawn || reloaded != "true") throw new Exception("reload failed " + reloaded);
        // Check the composited WPF layer, including its transparent background.
        // A running user instance is topmost too; raise this test window so WebView2 keeps compositing.
        SetWindowPos(handle, new IntPtr(-1), 0, 0, 0, 0, 0x0013);
        await System.Threading.Tasks.Task.Delay(250);
        int visible = 0;
        for (int attempt = 0; attempt < 12 && visible < 10; attempt++)
        {
            if (attempt > 0) await System.Threading.Tasks.Task.Delay(200);
            var layer = new System.Windows.Media.Imaging.RenderTargetBitmap(
                (int)view.ActualWidth, (int)view.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            layer.Render(view);
            var pixels = new byte[layer.PixelWidth * layer.PixelHeight * 4];
            layer.CopyPixels(pixels, layer.PixelWidth * 4, 0);
            visible = 0;
            for (int i = 3; i < pixels.Length; i += 4) if (pixels[i] > 0) visible++;
        }
        if (visible < 10 || visible > 90000) throw new Exception("Unexpected visible pixels " + visible + " view " + (int)view.ActualWidth + "x" + (int)view.ActualHeight + " visible=" + view.IsVisible);
        if ((GetWindowLong(handle, -20) & 0x08000020) != 0x08000020)
            throw new Exception("Overlay accepts input");
        // A borderless, invisible window covering the monitor must be detected as fullscreen; the work-area overlay must not.
        using (var probe = new InvisibleFullscreenProbe
        {
            FormBorderStyle = Forms.FormBorderStyle.None, ShowInTaskbar = false, StartPosition = Forms.FormStartPosition.Manual,
            Bounds = Forms.Screen.PrimaryScreen!.Bounds, Opacity = 0.01, BackColor = Color.Black
        })
        {
            probe.Show();
            await System.Threading.Tasks.Task.Delay(120);
            if (!IsFullscreenWindow(probe.Handle)) throw new Exception("fullscreen detect failed");
            probe.Close();
        }
        if (IsFullscreenWindow(handle, handle)) throw new Exception("overlay misdetected as fullscreen");
        // Toggling the fullscreen state must hide the overlay and bring it back.
        SetFullscreen(true);
        await System.Threading.Tasks.Task.Delay(120);
        if (IsVisible) throw new Exception("fullscreen hide failed");
        SetFullscreen(false);
        await System.Threading.Tasks.Task.Delay(200);
        if (!IsVisible) throw new Exception("fullscreen restore failed");
        // The overlay never resizes or slows down: sitting or sleeping must keep animating at display
        // rate, and one pointer movement must wake the cat on the very next frames without any jump.
        await view.CoreWebView2.ExecuteScriptAsync("cat.trigger('sleep')");
        bool asleep = false;
        for (int i = 0; i < 90; i++)
        {
            await System.Threading.Tasks.Task.Delay(200);
            string st = await view.CoreWebView2.ExecuteScriptAsync("__catDiag().state");
            if (st == "\"sleep\"" || st == "\"sit\"" || st == "\"lieDown\"") { asleep = true; break; }
        }
        if (!asleep) throw new Exception("cat did not settle: " + await view.CoreWebView2.ExecuteScriptAsync("__catDiag().state"));
        double framesBefore = double.Parse(await view.CoreWebView2.ExecuteScriptAsync("__catDiag().frames"), CultureInfo.InvariantCulture);
        var cpuBefore = Process.GetCurrentProcess().TotalProcessorTime;
        await System.Threading.Tasks.Task.Delay(1000);
        double framesAfter = double.Parse(await view.CoreWebView2.ExecuteScriptAsync("__catDiag().frames"), CultureInfo.InvariantCulture);
        double idleCpu = (Process.GetCurrentProcess().TotalProcessorTime - cpuBefore).TotalMilliseconds / 10.0;
        double idleFps = framesAfter - framesBefore;
        if (idleFps < 25) throw new Exception("idle animation slowed down: " + idleFps + " fps");
        double wakeFrames = framesAfter;
        Move(new Point(p.X + 30, p.Y + 12));
        await System.Threading.Tasks.Task.Delay(120);
        double wakeAfter = double.Parse(await view.CoreWebView2.ExecuteScriptAsync("__catDiag().frames"), CultureInfo.InvariantCulture);
        string wakeState = await view.CoreWebView2.ExecuteScriptAsync("__catDiag().state");
        if (wakeAfter - wakeFrames < 2 || wakeState.Contains("sleep") || wakeState.Contains("sit") || wakeState.Contains("lieDown"))
            throw new Exception("wake not immediate: " + wakeState + " frames " + (wakeAfter - wakeFrames));
        if (bounds != work || work.Width <= 0) throw new Exception("overlay bounds changed: " + bounds + " work=" + work);
        try
        {
            string isGoose = await view.CoreWebView2.ExecuteScriptAsync("((window.GooseRig && GooseRig.active) || (window.CatRig && CatRig.coat === 'goose')) ? '1' : ''");
            async System.Threading.Tasks.Task SnapPng(string name, int waitMs)
            {
                await System.Threading.Tasks.Task.Delay(waitMs);
                string du = await view.CoreWebView2.ExecuteScriptAsync("document.querySelector('#cat').toDataURL('image/png')");
                string rw = System.Text.Json.JsonSerializer.Deserialize<string>(du) ?? "";
                int cm = rw.IndexOf(',');
                if (cm > 0) File.WriteAllBytes(Path.Combine(folder, name + ".png"), Convert.FromBase64String(rw.Substring(cm + 1)));
            }
            if (isGoose.Contains("1"))
            {
                await view.CoreWebView2.ExecuteScriptAsync("window.__gooseForceYaw=1.15;window.__gooseFold=null;cat.trigger('idle')");
                await System.Threading.Tasks.Task.Delay(300);

                foreach (string sn in new[] { "walk", "run", "meow", "sleep", "idle", "sit", "pawLeft", "stretch" })
                {
                    await view.CoreWebView2.ExecuteScriptAsync("cat.trigger('" + sn + "')");
                    int wms = sn == "sleep" ? 2600 : (sn == "sit" ? 1300 : (sn == "pawLeft" ? 180 : 650));
                    await SnapPng("goose_" + sn, wms);
                }
                await view.CoreWebView2.ExecuteScriptAsync("window.GooseRig && GooseRig._seq && GooseRig._seq(2.9)");
                await SnapPng("goose_spin", 300);
                await view.CoreWebView2.ExecuteScriptAsync("window.GooseRig && GooseRig._seq && GooseRig._seq(4.5)");
                await SnapPng("goose_honk", 90);
                await view.CoreWebView2.ExecuteScriptAsync("window.GooseRig && GooseRig._seq && GooseRig._seq(6.9)");
                await SnapPng("goose_eggroll", 150);
                await view.CoreWebView2.ExecuteScriptAsync("window.GooseRig && GooseRig._seq && GooseRig._seq(7.6)");
                await SnapPng("goose_egg", 750);
                await view.CoreWebView2.ExecuteScriptAsync("window.GooseRig && GooseRig._rollAt && GooseRig._rollAt(0.08)");
                await SnapPng("goose_roll0", 90);
                await view.CoreWebView2.ExecuteScriptAsync("window.GooseRig && GooseRig._rollAt && GooseRig._rollAt(0.24)");
                await SnapPng("goose_roll", 80);
                await view.CoreWebView2.ExecuteScriptAsync("window.GooseRig && GooseRig._rollAt && GooseRig._rollAt(0.44)");
                await SnapPng("goose_roll2", 70);
                await view.CoreWebView2.ExecuteScriptAsync("window.GooseRig && GooseRig._rollAt && GooseRig._rollAt(0.64)");
                await SnapPng("goose_roll3", 70);
                await view.CoreWebView2.ExecuteScriptAsync("window.GooseRig && GooseRig._rollAt && GooseRig._rollAt(0.92)");
                await SnapPng("goose_roll4", 80);
                await view.CoreWebView2.ExecuteScriptAsync("window.GooseRig && GooseRig._rollAt && GooseRig._rollAt(1.30)");
                await SnapPng("goose_roll5", 780);
                await view.CoreWebView2.ExecuteScriptAsync("window.__gooseForceChase=1;window.GooseRig._rollAt(-1);cat.trigger('run')");
                await SnapPng("goose_chase", 600);
                await view.CoreWebView2.ExecuteScriptAsync("window.__gooseForceChase=0;cat.trigger('idle')");
            }
            else
            {
                // The cat skins are plain colour variants of one animal, so the same states are
                // enough to show that the paint hook and the palette still work.
                await view.CoreWebView2.ExecuteScriptAsync("CatRig.coat='" + coat + "';cat.trigger('idle')");
                foreach (string sn in new[] { "idle", "walk", "sit", "sleep" })
                {
                    await view.CoreWebView2.ExecuteScriptAsync("cat.trigger('" + sn + "')");
                    int wms = sn == "sleep" ? 2600 : (sn == "sit" ? 1300 : 650);
                    await SnapPng("cat_" + coat + "_" + sn, wms);
                }
                // Fastest chase speed: the native build caps the cat at 2400 rig units per second,
                // which is size/100 * 2400 screen pixels per second.
                await view.CoreWebView2.ExecuteScriptAsync("window.__resetSpeed && window.__resetSpeed()");
                int keepSpeed = speed;
                speed = 0;   // follow mode off, so the cat uses the native chase limit
                var fast = new Point(bounds.X + bounds.Width - 90, bounds.Y + 70);
                for (int i = 0; i < 60; i++)
                {
                    Send(fast, "");
                    await System.Threading.Tasks.Task.Delay(35);
                    if (closing) return;
                }
                speed = keepSpeed;
                string speedJson = await view.CoreWebView2.ExecuteScriptAsync("window.__catDiag ? JSON.stringify(window.__catDiag()) : ''");
                File.WriteAllText(Path.Combine(folder, "speed.txt"), speedJson);
                // Fastest follow gear: frames must keep coming at the display rate while the cat accelerates to top speed.
                string fpsA = System.Text.Json.JsonSerializer.Deserialize<string>(await view.CoreWebView2.ExecuteScriptAsync("window.__catDiag().frames + ',' + Math.round(performance.now())")) ?? "0,0";
                speed = 1500;
                for (int i = 0; i < 90; i++)
                {
                    var hop = i % 2 == 0 ? new Point(bounds.X + 60, bounds.Y + 60) : new Point(bounds.X + bounds.Width - 60, bounds.Y + bounds.Height - 60);
                    Send(hop, "");
                    await System.Threading.Tasks.Task.Delay(30);
                    if (closing) return;
                }
                string fpsB = System.Text.Json.JsonSerializer.Deserialize<string>(await view.CoreWebView2.ExecuteScriptAsync("window.__catDiag().frames + ',' + Math.round(performance.now()) + ',' + window.__catDiag().maxSpeed")) ?? "0,0,0";
                speed = keepSpeed;
                string[] fa = fpsA.Split(','), fb = fpsB.Split(',');
                double msFps = double.Parse(fb[1], CultureInfo.InvariantCulture) - double.Parse(fa[1], CultureInfo.InvariantCulture);
                int df = int.Parse(fb[0]) - int.Parse(fa[0]);
                File.WriteAllText(Path.Combine(folder, "fps.txt"), "fps=" + (msFps > 0 ? (df * 1000 / msFps).ToString("F1", CultureInfo.InvariantCulture) : "0") + " frames=" + df + " ms=" + Math.Round(msFps) + " maxSpeed=" + fb[2]);
                // Frame cap check: 30, 60 and auto must all produce clearly different drawn frame rates.
                async System.Threading.Tasks.Task<double> MeasureCap(int cap)
                {
                    fpsCap = cap;
                    string ca = System.Text.Json.JsonSerializer.Deserialize<string>(await view.CoreWebView2.ExecuteScriptAsync("window.__catDiag().frames + ',' + Math.round(performance.now())")) ?? "0,0";
                    for (int i = 0; i < 45; i++)
                    {
                        var hop = i % 2 == 0 ? new Point(bounds.X + 60, bounds.Y + 60) : new Point(bounds.X + bounds.Width - 60, bounds.Y + bounds.Height - 60);
                        Send(hop, "");
                        await System.Threading.Tasks.Task.Delay(30);
                        if (closing) return 0;
                    }
                    string cb = System.Text.Json.JsonSerializer.Deserialize<string>(await view.CoreWebView2.ExecuteScriptAsync("window.__catDiag().frames + ',' + Math.round(performance.now())")) ?? "0,0";
                    string[] xa = ca.Split(','), xb = cb.Split(',');
                    double cms = double.Parse(xb[1], CultureInfo.InvariantCulture) - double.Parse(xa[1], CultureInfo.InvariantCulture);
                    return cms > 0 ? (int.Parse(xb[0]) - int.Parse(xa[0])) * 1000 / cms : 0;
                }
                double cap30 = await MeasureCap(30), cap60 = await MeasureCap(60), capAuto = await MeasureCap(0);
                fpsCap = 0;
                string monHz = await view.CoreWebView2.ExecuteScriptAsync("monitorHz");
                string avgMs = await view.CoreWebView2.ExecuteScriptAsync("renderAvgMs.toFixed(2)");
                File.WriteAllText(Path.Combine(folder, "fps_limits.txt"), "cap30=" + cap30.ToString("F1", CultureInfo.InvariantCulture) + " cap60=" + cap60.ToString("F1", CultureInfo.InvariantCulture) + " auto=" + capAuto.ToString("F1", CultureInfo.InvariantCulture) + " monitorHz=" + monHz + " avgMs=" + avgMs);
                // Yarn ball: a drag spawns it at the pointer and the cat grabs it with both paws.
                var dragPoint = new Point(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
                origin = new Point(dragPoint.X - 60, dragPoint.Y - 30);
                Send(dragPoint, "drag");
                await System.Threading.Tasks.Task.Delay(450);
                await SnapPng("cat_yarn_drag", 150);
                Send(dragPoint, "drop");
                origin = null;
                string probe = await view.CoreWebView2.ExecuteScriptAsync("window.__coatProbe || window.__siameseProbe || ''");
                if (probe.Length > 0) File.WriteAllText(Path.Combine(folder, "probe.txt"), probe);
                // A fixed portrait of every skin, so all coats can be checked from the same angle.
                await view.CoreWebView2.ExecuteScriptAsync("window.__coatProbeOn=true");
                foreach (string pk in new[] { "black", "orange", "calico", "ragdoll", "tabby", "siamese", "abyssinian", "wolf" })
                {
                    await view.CoreWebView2.ExecuteScriptAsync("CatRig.coat='" + pk + "'");
                    string portrait = await view.CoreWebView2.ExecuteScriptAsync("window.__catPortrait ? window.__catPortrait() : 'NOPORTRAIT'");
                    try
                    {
                        string b64 = portrait.Trim().Trim('"');
                        int cut = b64.IndexOf(',');
                        if (b64.StartsWith("data:") && cut > 0)
                        {
                            string data = b64.Substring(cut + 1).Replace("\r", "").Replace("\n", "").Replace(" ", "");
                            File.WriteAllBytes(Path.Combine(folder, "cat_" + pk + "_portrait.png"), Convert.FromBase64String(data));
                            File.WriteAllText(Path.Combine(folder, "portrait.txt"), pk + " ok len=" + data.Length);
                        }
                        else File.WriteAllText(Path.Combine(folder, "portrait.txt"), pk + " no data url: " + b64.Substring(0, Math.Min(120, b64.Length)));
                    }
                    catch (Exception ex) { File.WriteAllText(Path.Combine(folder, "portrait.txt"), pk + " decode failed: " + ex.Message); }
                }
            }
        }
        catch { }
        // The 1.5.4.4 pointer pack of the native build has to install cleanly.
        bool packOk = Laser.ApplyCursorPack();
        File.WriteAllText(Path.Combine(folder, "pack.txt"), "pack=" + packOk + " err=" + Laser.PackError + " mode=" + Laser.Mode);
        string credits = CreditsText();
        File.WriteAllText(Path.Combine(folder, "credits.txt"), credits);
        // Preview of the decorated credits card, so its layout can be checked from the self-test.
        try
        {
            using var card = new CreditsBox("致谢", credits);
            using var preview = card.RenderPreview();
            preview.Save(Path.Combine(folder, "credits.png"), ImageFormat.Png);
        }
        catch (Exception ex) { Diag("致谢预览失败: " + ex.Message); }
        string log = fishLog + " " + result + " visible pixels " + visible + " fullscreen ok wake ok idle " + idleFps.ToString("F0", CultureInfo.InvariantCulture) + "fps " + idleCpu.ToString("F0", CultureInfo.InvariantCulture) + "%" + (packOk ? " pack ok" : " pack FAILED " + Laser.PackError) + " credits " + credits.Length;
        if (custom) log = await view.CoreWebView2.ExecuteScriptAsync("JSON.stringify(PetSprite.stats())") + " " + log;
        File.WriteAllText(Path.Combine(folder, "test.log"), log);
        Close();
    }

    static bool NearBody(float x, float y)
    {
        if (FishArt.IsBodyPoint(x, y)) return true;
        for (int k = 0; k < 8; k++)
        {
            double a = k * Math.PI / 4;
            if (FishArt.IsBodyPoint(x + 0.55f * (float)Math.Cos(a), y + 0.55f * (float)Math.Sin(a))) return true;
        }
        return false;
    }

    async System.Threading.Tasks.Task<string> FishTest()
    {
        var cursor = new FishCursor();
        cursor.Prepare();
        var set = cursor.Frames!;
        float cs = Laser.CursorScale;
        float pxScale = FishArt.PixelScale(cs);
        if (set.Width != FishArt.PixelWidth(cs) || set.Height != FishArt.PixelHeight(cs))
            throw new Exception("fish frame dimensions " + set.Width + "x" + set.Height);
        if (set.HotX != FishArt.PixelHotX(cs) || set.HotY != FishArt.PixelHotY(cs))
            throw new Exception("fish hotspot mismatch " + set.HotX + "," + set.HotY);
        var states = new[] { FishState.Normal, FishState.Interactive, FishState.Typing, FishState.Busy, FishState.Swim };
        int totalFrames = 0;
        foreach (var state in states)
        {
            var list = set.Get(state);
            int expected = FishArt.Frames(state);
            if (list.Length != expected) throw new Exception("fish frame count " + state);
            totalFrames += expected;
            for (int i = 0; i < list.Length; i++)
            {
                if (list[i].Length != set.Width * set.Height * 4) throw new Exception("fish frame size " + state);
                bool visible = false;
                for (int k = 3; k < list[i].Length; k += 4) if (list[i][k] > 16) { visible = true; break; }
                if (!visible) throw new Exception("fish frame empty " + state + " " + i);
            }
            int differing = 0;
            for (int i = 1; i < list.Length; i++)
            {
                int diff = 0;
                var a = list[0]; var b = list[i];
                for (int k = 0; k < a.Length; k++) if (a[k] != b[k]) { diff++; if (diff >= 60) break; }
                if (diff >= 60) differing++;
            }
            if (differing < list.Length / 2) throw new Exception("fish animation static " + state + " " + differing + "/" + list.Length);
        }
        // Actual visual size of the diagonal fish (must stay clear but not oversized).
        int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;
        var normal0 = set.Normal[0];
        for (int y = 0; y < set.Height; y++)
            for (int x = 0; x < set.Width; x++)
                if (normal0[(y * set.Width + x) * 4 + 3] > 24)
                {
                    minX = Math.Min(minX, x); maxX = Math.Max(maxX, x);
                    minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
                }
        int bboxW = maxX - minX + 1, bboxH = maxY - minY + 1;
        if (bboxW < (int)(30 * cs) || bboxW > (int)(52 * cs) || bboxH < (int)(32 * cs) || bboxH > (int)(54 * cs))
            throw new Exception("fish size out of range " + bboxW + "x" + bboxH);
        // Busy eye: the pupil orbit must stay inside the eye socket, which must stay inside the head.
        if (FishArt.OrbitRadius + FishArt.PupilRadius > FishArt.SocketRadius - 0.1f)
            throw new Exception("busy pupil can leave socket");
        float checkR = FishArt.SocketRadius + 0.32f;
        for (int i = 0; i < 24; i++)
        {
            double a = i * Math.PI / 12;
            if (!FishArt.IsBodyPoint(FishArt.EyeX + (float)Math.Cos(a) * checkR, FishArt.EyeY + (float)Math.Sin(a) * checkR))
                throw new Exception("eye socket outside head");
        }
        var busy = set.Busy;
        int orbitSteps = 0;
        double[]? prevCentroid = null;
        for (int i = 0; i < busy.Length; i++)
        {
            float t = i / (float)busy.Length, phase = t * MathF.PI * 2f;
            float tilt = FishArt.BaseTilt + 2.2f * MathF.Sin(phase * 2f);
            float rad = tilt * MathF.PI / 180f;
            float ecx = FishArt.EyeX * MathF.Cos(rad) - FishArt.EyeY * MathF.Sin(rad);
            float ecy = FishArt.EyeX * MathF.Sin(rad) + FishArt.EyeY * MathF.Cos(rad);
            double sx = 0, sy = 0; int count = 0;
            var frame = busy[i];
            for (int py = 0; py < set.Height; py++)
                for (int px = 0; px < set.Width; px++)
                {
                    int o = (py * set.Width + px) * 4;
                    int a = frame[o + 3];
                    if (a < 100) continue;
                    int b = frame[o] * 255 / a, g = frame[o + 1] * 255 / a, r = frame[o + 2] * 255 / a;
                    if (r > 125 || g > 125 || b > 125 || r > b + 16) continue;
                    float dx = ((px + 0.5f) - set.HotX) / pxScale, dy = ((py + 0.5f) - set.HotY) / pxScale;
                    double dist = Math.Sqrt((dx - ecx) * (dx - ecx) + (dy - ecy) * (dy - ecy));
                    if (dist > FishArt.SocketRadius + 0.3) throw new Exception("busy eye left socket " + dist);
                    sx += dx; sy += dy; count++;
                }
            if (count < 2) throw new Exception("busy eye missing frame " + i + " count " + count);
            double mx = sx / count, my = sy / count;
            double md = Math.Sqrt((mx - ecx) * (mx - ecx) + (my - ecy) * (my - ecy));
            if (md < 0.55 || md > FishArt.SocketRadius - 0.15) throw new Exception("busy pupil not orbiting " + md);
            if (prevCentroid != null)
            {
                double step = Math.Sqrt((mx - prevCentroid[0]) * (mx - prevCentroid[0]) + (my - prevCentroid[1]) * (my - prevCentroid[1]));
                if (step > 0.12) orbitSteps++;
            }
            prevCentroid = new[] { mx, my };
        }
        if (orbitSteps < busy.Length / 2) throw new Exception("busy eye barely moves " + orbitSteps);
        // Typing eye: an upright question mark, readable size and kept inside the fish head.
        var typing = set.Typing;
        for (int i = 0; i < typing.Length; i++)
        {
            float t = i / (float)typing.Length, phase = t * MathF.PI * 2f;
            float tilt = FishArt.BaseTilt + 1.2f * MathF.Sin(phase);
            float rad = tilt * MathF.PI / 180f;
            float ecx = FishArt.EyeX * MathF.Cos(rad) - FishArt.EyeY * MathF.Sin(rad);
            float ecy = FishArt.EyeX * MathF.Sin(rad) + FishArt.EyeY * MathF.Cos(rad);
            float dminX = float.MaxValue, dmaxX = float.MinValue, dminY = float.MaxValue, dmaxY = float.MinValue;
            int count = 0;
            var frame = typing[i];
            for (int py = 0; py < set.Height; py++)
                for (int px = 0; px < set.Width; px++)
                {
                    int o = (py * set.Width + px) * 4;
                    int a = frame[o + 3];
                    if (a < 100) continue;
                    int b = frame[o] * 255 / a, g = frame[o + 1] * 255 / a, r = frame[o + 2] * 255 / a;
                    if (r > 125 || g > 125 || b > 125) continue;
                    float dx = ((px + 0.5f) - set.HotX) / pxScale, dy = ((py + 0.5f) - set.HotY) / pxScale;
                    float lx = dx * MathF.Cos(rad) + dy * MathF.Sin(rad);
                    float ly = -dx * MathF.Sin(rad) + dy * MathF.Cos(rad);
                    if (!NearBody(lx, ly)) throw new Exception("question mark left head");
                    dminX = Math.Min(dminX, dx); dmaxX = Math.Max(dmaxX, dx);
                    dminY = Math.Min(dminY, dy); dmaxY = Math.Max(dmaxY, dy);
                    count++;
                }
            if (count < 6) throw new Exception("question mark missing frame " + i + " count " + count);
            float qw = dmaxX - dminX, qh = dmaxY - dminY;
            if (qh < 5.5f || qh > 11.5f || qw < 1.9f || qw > 8f)
                throw new Exception("question mark size " + qw + "x" + qh);
        }
        // System cursor role detection and static fallback assets.
        if (Laser.RoleFor(Laser.HandHandle) != CursorRole.Hand || Laser.RoleFor(Laser.IBeamHandle) != CursorRole.Typing ||
            Laser.RoleFor(Laser.WaitHandle) != CursorRole.Busy || Laser.RoleFor(new IntPtr(0x123456)) != CursorRole.Normal)
            throw new Exception("cursor role mapping failed");
        if (Laser.Ids.Count < 14) throw new Exception("cursor roles incomplete");
        using (var icon = FishArt.RenderStatic(FishState.Interactive, cs))
        {
            if (icon.Width != set.Width || icon.Height != set.Height) throw new Exception("static icon size " + icon.Width + "x" + icon.Height);
        }
        // Layered window: style, placement, animation loop, state switching and hiding.
        cursor.InitWindow();
        try
        {
            int ex = GetWindowLong(cursor.Handle, -20);
            if ((ex & 0x080800A8) != 0x080800A8) throw new Exception("fish window style " + ex.ToString("X"));
            var fp = new Point(work.X + work.Width / 2 + 60, work.Y + work.Height / 2 + 40);
            cursor.TickTest(fp, FishState.Interactive);
            if (!cursor.WindowVisible || cursor.CurrentState != FishState.Interactive) throw new Exception("fish show failed");
            var wr = cursor.WindowBounds;
            if (wr.X != fp.X - cursor.HotX || wr.Y != fp.Y - cursor.HotY || wr.Width != set.Width || wr.Height != set.Height)
                throw new Exception("fish placement " + wr + " point " + fp);
            int framesBefore = cursor.FrameChanges;
            await System.Threading.Tasks.Task.Delay(150);
            cursor.TickTest(fp, FishState.Interactive);
            if (cursor.FrameChanges <= framesBefore) throw new Exception("fish animation stalled");
            var fp2 = new Point(fp.X + 24, fp.Y - 14);
            cursor.TickTest(fp2, FishState.Typing);
            await System.Threading.Tasks.Task.Delay(50);
            cursor.TickTest(fp2, FishState.Typing);
            wr = cursor.WindowBounds;
            if (cursor.CurrentState != FishState.Typing || wr.X != fp2.X - cursor.HotX || wr.Y != fp2.Y - cursor.HotY)
                throw new Exception("fish follow failed " + wr);
            cursor.TickTest(fp2, FishState.Swim);
            if (cursor.CurrentState != FishState.Swim) throw new Exception("fish state failed");
            cursor.Animated = false;
            cursor.Tick(fp2);
            if (cursor.WindowVisible) throw new Exception("fish did not hide when animated off");
            cursor.TickTest(fp2, FishState.Normal);
            cursor.TickTest(fp2, FishState.Normal, false);
            if (cursor.WindowVisible) throw new Exception("fish did not hide when cursor hidden");
            if (cursor.StateChanges < 4) throw new Exception("fish state changes " + cursor.StateChanges);
        }
        finally { cursor.DisposeWindow(); }
        return "fish " + set.Width + "x" + set.Height + " bbox " + bboxW + "x" + bboxH + " frames " + totalFrames + " orbit " + orbitSteps + " ok";
    }
}
