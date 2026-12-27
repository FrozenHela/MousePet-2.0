using System;
using System.Drawing;
using System.Runtime.InteropServices;

// A tiny topmost, click-through layered window that draws the animated fish right at the
// pointer. The window is owned by the cursor-sampler thread so movement and animation never
// wait on the WPF dispatcher or the WebView2 message queue.
internal sealed class FishCursor
{
    const int WS_POPUP = unchecked((int)0x80000000);
    const int WS_EX_TOPMOST = 0x00000008;
    const int WS_EX_TRANSPARENT = 0x00000020;
    const int WS_EX_TOOLWINDOW = 0x00000080;
    const int WS_EX_LAYERED = 0x00080000;
    const int WS_EX_NOACTIVATE = 0x08000000;
    const int SW_SHOWNOACTIVATE = 4;
    const int SW_HIDE = 0;
    const int ULW_ALPHA = 2;
    const uint SWP_NOSIZE = 0x0001, SWP_NOMOVE = 0x0002, SWP_NOACTIVATE = 0x0010, SWP_NOOWNERZORDER = 0x0200;

    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct SIZE { public int Width, Height; }
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }
    [StructLayout(LayoutKind.Sequential)]
    struct BITMAPINFOHEADER
    {
        public int biSize, biWidth, biHeight;
        public short biPlanes, biBitCount;
        public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
    }
    [StructLayout(LayoutKind.Sequential)] struct BITMAPINFO { public BITMAPINFOHEADER bmiHeader; public int bmiColors; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WNDCLASSEX
    {
        public int cbSize, style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra, cbWndExtra;
        public IntPtr hInstance, hIcon, hCursor, hbrBackground;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpszMenuName;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpszClassName;
        public IntPtr hIconSm;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct MSG { public IntPtr hwnd; public int message; public IntPtr wParam, lParam; public int time, ptX, ptY; }

    delegate IntPtr WndProcDelegate(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32")] static extern bool ShowWindow(IntPtr hWnd, int command);
    [DllImport("user32")] static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize,
        IntPtr hdcSrc, ref POINT pptSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);
    [DllImport("user32")] static extern bool SetWindowPos(IntPtr hWnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32")] static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32")] static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32")] static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
    [DllImport("user32", EntryPoint = "PeekMessageW")] static extern bool PeekMessage(out MSG msg, IntPtr hWnd, uint min, uint max, uint remove);
    [DllImport("user32")] static extern bool TranslateMessage(ref MSG msg);
    [DllImport("user32", EntryPoint = "DispatchMessageW")] static extern IntPtr DispatchMessage(ref MSG msg);
    [DllImport("user32", EntryPoint = "DefWindowProcW")] static extern IntPtr DefWindowProc(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32", EntryPoint = "RegisterClassExW", SetLastError = true)] static extern ushort RegisterClassEx(ref WNDCLASSEX windowClass);
    [DllImport("user32", EntryPoint = "CreateWindowExW", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateWindowEx(int exStyle, string className, string title,
        int style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32")] static extern bool DestroyWindow(IntPtr hWnd);
    [DllImport("kernel32", EntryPoint = "GetModuleHandleW")] static extern IntPtr GetModuleHandle(string? name);
    [DllImport("gdi32")] static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32")] static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32")] static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFO info, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32")] static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32")] static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);

    FishFrameSet? set;
    IntPtr hwnd, memDc, hBitmap, oldBitmap, dibBits, screenDc;
    int width, height, hotX, hotY;
    WndProcDelegate? windowProc;
    string? className;
    FishState state = FishState.Normal;
    long stateStart;
    int frameIndex = -1;
    Point lastPoint = new(int.MinValue, int.MinValue);
    bool visible;
    long lastTopmost;
    volatile bool topDirty = true;

    // Set by the UI thread; read by the sampler thread.
    public volatile bool Drag;
    public volatile bool Animated;
    public volatile bool Suspended;

    // Diagnostics for the self-test.
    public FishFrameSet? Frames => set;
    public IntPtr Handle => hwnd;
    public bool WindowVisible => visible;
    public FishState CurrentState => state;
    public int CurrentFrame => frameIndex;
    public int StateChanges { get; private set; }
    public int FrameChanges { get; private set; }
    public int LayerUpdates { get; private set; }
    public int Width => width;
    public int Height => height;
    public int HotX => hotX;
    public int HotY => hotY;
    public bool TopDirty { get => topDirty; set => topDirty = value; }

    public Rectangle WindowBounds
    {
        get
        {
            if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out var rect)) return Rectangle.Empty;
            return Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
        }
    }

    public void Prepare()
    {
        if (set != null) return;
        float scale = Laser.CursorScale;
        set = FishArt.RenderAll(scale);
        width = set.Width;
        height = set.Height;
        hotX = set.HotX;
        hotY = set.HotY;
    }

    public void InitWindow()
    {
        if (hwnd != IntPtr.Zero) return;
        if (set == null) Prepare();
        windowProc = WndProc;
        IntPtr instance = GetModuleHandle(null);
        className = "CatCursorFishPointer_" + Guid.NewGuid().ToString("N");
        var wc = new WNDCLASSEX
        {
            cbSize = Marshal.SizeOf<WNDCLASSEX>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(windowProc),
            hInstance = instance,
            lpszClassName = className
        };
        if (RegisterClassEx(ref wc) == 0)
            throw new Exception("注册小鱼指针窗口失败 " + Marshal.GetLastWin32Error());
        hwnd = CreateWindowEx(WS_EX_TOPMOST | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_LAYERED | WS_EX_NOACTIVATE,
            className, "CatCursorFishPointer", WS_POPUP, -32000, -32000, width, height,
            IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
        if (hwnd == IntPtr.Zero)
            throw new Exception("创建小鱼指针窗口失败 " + Marshal.GetLastWin32Error());
        var header = new BITMAPINFOHEADER
        {
            biSize = Marshal.SizeOf<BITMAPINFOHEADER>(), biWidth = width, biHeight = -height,
            biPlanes = 1, biBitCount = 32, biCompression = 0
        };
        var info = new BITMAPINFO { bmiHeader = header };
        hBitmap = CreateDIBSection(IntPtr.Zero, ref info, 0, out dibBits, IntPtr.Zero, 0);
        if (hBitmap == IntPtr.Zero)
            throw new Exception("创建小鱼指针画布失败 " + Marshal.GetLastWin32Error());
        memDc = CreateCompatibleDC(IntPtr.Zero);
        oldBitmap = SelectObject(memDc, hBitmap);
        screenDc = GetDC(IntPtr.Zero);
        if (memDc == IntPtr.Zero || oldBitmap == IntPtr.Zero || screenDc == IntPtr.Zero)
            throw new Exception("准备小鱼指针画布失败");
    }

    public void Pump()
    {
        while (PeekMessage(out var msg, IntPtr.Zero, 0, 0, 1))
        {
            TranslateMessage(ref msg);
            DispatchMessage(ref msg);
        }
    }

    public void Tick(Point point)
    {
        if (Suspended || !Animated || hwnd == IntPtr.Zero)
        {
            Hide();
            return;
        }
        if (!Laser.QueryPointer(out CursorRole role))
        {
            Hide();
            return;
        }
        Advance(point, Drag ? FishState.Swim : StateFor(role));
    }

    // Deterministic path for the self-test; skips system-cursor polling.
    public void TickTest(Point point, FishState next, bool showing = true)
    {
        if (hwnd == IntPtr.Zero) throw new InvalidOperationException("window not initialized");
        if (!showing)
        {
            Hide();
            return;
        }
        Advance(point, next);
    }

    static FishState StateFor(CursorRole role) => role switch
    {
        CursorRole.Hand => FishState.Interactive,
        CursorRole.Typing => FishState.Typing,
        CursorRole.Busy => FishState.Busy,
        _ => FishState.Normal
    };

    void Advance(Point point, FishState next)
    {
        long now = Environment.TickCount64;
        if (next != state || stateStart == 0)
        {
            state = next;
            stateStart = now;
            frameIndex = -1;
            StateChanges++;
        }
        int count = set!.Count(state);
        int index = (int)((now - stateStart) / FishArt.FrameMs) % count;
        bool frameDirty = index != frameIndex;
        if (frameDirty)
        {
            frameIndex = index;
            byte[] pixels = set.Get(state)[index];
            Marshal.Copy(pixels, 0, dibBits, pixels.Length);
            FrameChanges++;
        }
        bool positionDirty = point != lastPoint;
        if (!visible)
        {
            UpdateLayered(point.X - hotX, point.Y - hotY);
            ShowWindow(hwnd, SW_SHOWNOACTIVATE);
            visible = true;
            lastPoint = point;
            topDirty = true;
        }
        else if (frameDirty || positionDirty)
        {
            UpdateLayered(point.X - hotX, point.Y - hotY);
            lastPoint = point;
        }
        if (topDirty || now - lastTopmost >= 500)
        {
            topDirty = false;
            lastTopmost = now;
            SetWindowPos(hwnd, new IntPtr(-1), 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
        }
    }

    void UpdateLayered(int x, int y)
    {
        var destination = new POINT { X = x, Y = y };
        var size = new SIZE { Width = width, Height = height };
        var source = new POINT { X = 0, Y = 0 };
        var blend = new BLENDFUNCTION { BlendOp = 0, BlendFlags = 0, SourceConstantAlpha = 255, AlphaFormat = 1 };
        if (!UpdateLayeredWindow(hwnd, screenDc, ref destination, ref size, memDc, ref source, 0, ref blend, ULW_ALPHA))
            throw new Exception("更新小鱼指针位图失败 " + Marshal.GetLastWin32Error());
        LayerUpdates++;
    }

    void Hide()
    {
        if (!visible) return;
        ShowWindow(hwnd, SW_HIDE);
        visible = false;
        lastPoint = new Point(int.MinValue, int.MinValue);
        frameIndex = -1;
        stateStart = 0;
    }

    public void NotifyTopmost() => topDirty = true;
    public void SetDrag(bool on) => Drag = on;
    public void SetAnimated(bool on)
    {
        Animated = on;
        if (on) topDirty = true;
    }
    public void SetSuspended(bool on) => Suspended = on;

    public void DisposeWindow()
    {
        if (hwnd != IntPtr.Zero)
        {
            DestroyWindow(hwnd);
            hwnd = IntPtr.Zero;
        }
        if (oldBitmap != IntPtr.Zero && memDc != IntPtr.Zero)
        {
            SelectObject(memDc, oldBitmap);
            oldBitmap = IntPtr.Zero;
        }
        if (hBitmap != IntPtr.Zero)
        {
            DeleteObject(hBitmap);
            hBitmap = IntPtr.Zero;
        }
        if (memDc != IntPtr.Zero)
        {
            DeleteDC(memDc);
            memDc = IntPtr.Zero;
        }
        if (screenDc != IntPtr.Zero)
        {
            ReleaseDC(IntPtr.Zero, screenDc);
            screenDc = IntPtr.Zero;
        }
        visible = false;
    }

    IntPtr WndProc(IntPtr hWnd, int message, IntPtr wParam, IntPtr lParam)
    {
        switch (message)
        {
            case 0x0084: return new IntPtr(-1); // WM_NCHITTEST: HTTRANSPARENT, clicks fall through
            case 0x0021: return new IntPtr(3);  // WM_MOUSEACTIVATE: MA_NOACTIVATE
            case 0x0014: return new IntPtr(1);  // WM_ERASEBKGND
            case 0x0020: return new IntPtr(1);  // WM_SETCURSOR: leave the system cursor alone
        }
        return DefWindowProc(hWnd, message, wParam, lParam);
    }
}
