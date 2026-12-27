using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

internal enum CursorRole { Normal, Hand, Typing, Busy }

// Manages the real Windows cursor slots. While the animated fish window runs, every system
// cursor role is swapped for a fully transparent cursor so only the animated fish is visible;
// when the overlay is hidden (fullscreen) the slots receive static fish icons instead, and
// Restore reloads the user's own scheme without writing to the registry.
internal static class Laser
{
    [StructLayout(LayoutKind.Sequential)]
    struct IconInfo { public int fIcon, x, y; public IntPtr mask, color; }

    [StructLayout(LayoutKind.Sequential)]
    struct CursorInfo { public int cbSize, flags; public IntPtr hCursor; public int x, y; }

    [StructLayout(LayoutKind.Sequential)]
    struct BitmapInfoHeader
    {
        public int biSize, biWidth, biHeight;
        public short biPlanes, biBitCount;
        public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct BitmapInfo { public BitmapInfoHeader bmiHeader; public int bmiColors; }

    [DllImport("user32")] static extern bool GetIconInfo(IntPtr icon, out IconInfo info);
    [DllImport("user32")] static extern IntPtr CreateIconIndirect(ref IconInfo info);
    [DllImport("user32")] static extern bool SetSystemCursor(IntPtr cursor, int id);
    [DllImport("user32")] static extern bool DestroyIcon(IntPtr icon);
    [DllImport("user32", EntryPoint = "LoadCursorW")] static extern IntPtr LoadCursor(IntPtr instance, IntPtr id);
    [DllImport("user32")] static extern bool DestroyCursor(IntPtr cursor);
    [DllImport("user32", SetLastError = true)] static extern IntPtr CreateIconFromResourceEx(byte[] bits, uint size, bool icon, uint version, int width, int height, uint flags);
    [DllImport("user32")] static extern bool GetCursorInfo(ref CursorInfo info);
    [DllImport("user32")] static extern bool DrawIconEx(IntPtr hdc, int x, int y, IntPtr icon, int width, int height, int step, IntPtr brush, uint flags);
    [DllImport("user32")] static extern int GetSystemMetrics(int index);
    [DllImport("user32")] static extern bool SystemParametersInfo(int action, int param, IntPtr value, int flags);
    [DllImport("gdi32")] static extern IntPtr CreateBitmap(int width, int height, uint planes, uint bitsPerPixel, byte[] bits);
    [DllImport("gdi32")] static extern IntPtr CreateDIBSection(IntPtr hdc, ref BitmapInfo info, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32")] static extern bool DeleteObject(IntPtr obj);
    [DllImport("user32")] static extern IntPtr CopyIcon(IntPtr icon);
    [DllImport("gdi32", EntryPoint = "GetObject")] static extern int GetObject(IntPtr handle, int type, IntPtr buffer, int size);
    [DllImport("gdi32")] static extern int GetDIBits(IntPtr hdc, IntPtr bitmap, uint start, uint lines, byte[] bits, ref BitmapInfo info, uint usage);
    [DllImport("user32")] static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32")] static extern int ReleaseDC(IntPtr window, IntPtr hdc);
    [DllImport("gdi32")] static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32")] static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
    [DllImport("gdi32")] static extern bool BitBlt(IntPtr dest, int x, int y, int width, int height, IntPtr src, int srcX, int srcY, uint rop);
    [DllImport("gdi32")] static extern bool DeleteDC(IntPtr hdc);

    // Every standard cursor role: normal, I-beam, wait, cross, up, size, icon, four diagonals,
    // all-scroll, unavailable, hand, app-starting and help.
    static readonly int[] CursorIds =
    {
        32512, 32513, 32514, 32515, 32516, 32642, 32643, 32644,
        32645, 32646, 32648, 32649, 32650, 32651
    };
    public static IReadOnlyList<int> Ids => CursorIds;

    static int mode; // 0 = user's scheme, 1 = transparent animated mode, 2 = static fish fallback
    static IntPtr handHandle, ibeamHandle, waitHandle;
    static IntPtr blankTemplate;
    static readonly Dictionary<FishState, IntPtr> staticTemplates = new();

    public static int Mode => mode;
    public static int CursorSize => Math.Max(32, GetSystemMetrics(13));
    public static float CursorScale => CursorSize / 32f;
    public static int HotX => FishArt.PixelHotX(CursorScale);
    public static int HotY => FishArt.PixelHotY(CursorScale);

    public static IntPtr HandHandle => handHandle != IntPtr.Zero ? handHandle : (handHandle = LoadCursor(IntPtr.Zero, (IntPtr)32649));
    public static IntPtr IBeamHandle => ibeamHandle != IntPtr.Zero ? ibeamHandle : (ibeamHandle = LoadCursor(IntPtr.Zero, (IntPtr)32513));
    public static IntPtr WaitHandle => OriginalWait;

    // SPI_SETCURSORS reloads the user's scheme without writing to the registry.
    public static bool Restore()
    {
        bool ok = SystemParametersInfo(0x57, 0, IntPtr.Zero, 0);
        mode = 0;
        return ok;
    }

    public static void ApplyTransparent()
    {
        if (mode == 1) return;
        IntPtr blank = BlankTemplate();
        ReplaceAll(id => SetCursor(blank, 0, 0, id));
        mode = 1;
    }

    public static void ApplyStatic()
    {
        if (mode == 2) return;
        int hx = HotX, hy = HotY;
        ReplaceAll(id => SetCursor(StaticTemplate(StaticStateFor(id)), hx, hy, id));
        mode = 2;
    }

    // The 1.5.4.4 pointer pack of the native build: the .cur/.ani assets that ship next to the
    // executable are loaded straight into the system slots, animated wait/working cursors first.
    static readonly (string Name, int Id, bool Animated)[] PackDefs =
    {
        ("Default", 32512, false), ("IBeam", 32513, false), ("Wait", 32514, true),
        ("Cross", 32515, false), ("Up", 32516, false), ("SizeNWSE", 32642, false),
        ("SizeNESW", 32643, false), ("SizeWE", 32644, false), ("SizeNS", 32645, false),
        ("SizeAll", 32646, false), ("No", 32648, false), ("Hand", 32649, false),
        ("AppStarting", 32650, true), ("Help", 32651, false)
    };
    static readonly int[] PackSizes = { 32, 40, 48, 56, 64, 72, 80, 96 };

    // Empty when the pack installed cleanly, otherwise the slot that failed.
    public static string PackError = "";

    public static bool ApplyCursorPack()
    {
        PackError = "";
        int size = CursorSize, assetSize = PackSizes[0], best = Math.Abs(size - assetSize);
        foreach (int candidate in PackSizes)
        {
            int diff = Math.Abs(size - candidate);
            if (diff < best) { best = diff; assetSize = candidate; }
        }
        bool ok = true;
        foreach (var def in PackDefs)
        {
            string tail = assetSize.ToString();
            bool loaded = false;
            if (def.Animated) loaded = LoadAnimated((def.Id == 32514 ? "wait-" : "working-") + tail, def.Id);
            if (!loaded) loaded = LoadCursorResource(def.Name + "-" + tail + ".cur", def.Id);
            if (!loaded) { ok = false; if (PackError.Length == 0) PackError = def.Name; }
        }
        mode = 3;
        return ok;
    }

    // The whole pack is embedded in the executable and loaded straight from memory: nothing is
    // written next to the exe or into %LOCALAPPDATA%.
    static byte[]? CursorBytes(string file)
    {
        try
        {
            using var stream = typeof(Laser).Assembly.GetManifestResourceStream("cursors." + file);
            if (stream == null) return null;
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            return memory.ToArray();
        }
        catch { return null; }
    }

    // A .cur/.ani file is an ICONDIR plus 16-byte entries. For a static cursor the image bits with
    // the 4-byte hotspot prepended are exactly the RT_CURSOR layout CreateIconFromResourceEx expects.
    static bool LoadCursorResource(string file, int id)
    {
        byte[]? data = CursorBytes(file);
        if (data == null || data.Length < 6 || data[0] != 0 || data[1] != 0 || data[2] != 2 || data[3] != 0) return false;
        int count = data[4] | (data[5] << 8);
        int want = CursorSize, bestDiff = int.MaxValue, hotX = 0, hotY = 0, bytes = 0, offset = 0;
        for (int i = 0; i < count; i++)
        {
            int e = 6 + i * 16;
            if (e + 16 > data.Length) break;
            int w = data[e] == 0 ? 256 : data[e];
            int size = data[e + 8] | (data[e + 9] << 8) | (data[e + 10] << 16) | (data[e + 11] << 24);
            int off = data[e + 12] | (data[e + 13] << 8) | (data[e + 14] << 16) | (data[e + 15] << 24);
            if (size <= 0 || off <= 0 || off + size > data.Length) continue;
            int diff = Math.Abs(w - want);
            if (diff >= bestDiff) continue;
            bestDiff = diff;
            hotX = data[e + 4] | (data[e + 5] << 8);
            hotY = data[e + 6] | (data[e + 7] << 8);
            bytes = size;
            offset = off;
        }
        if (bytes <= 0) return false;
        var resource = new byte[4 + bytes];
        resource[0] = (byte)hotX; resource[1] = (byte)(hotX >> 8);
        resource[2] = (byte)hotY; resource[3] = (byte)(hotY >> 8);
        Buffer.BlockCopy(data, offset, resource, 4, bytes);
        IntPtr cursor = CreateIconFromResourceEx(resource, (uint)resource.Length, false, 0x00030000, 0, 0, 0);
        if (cursor == IntPtr.Zero) return false;
        if (!SetSystemCursor(cursor, id)) { DestroyCursor(cursor); return false; }
        return true;
    }

    // Animated .ani cursors can only be opened through a file path, so the embedded bytes go to one
    // temporary file that is deleted right after Windows has loaded the cursor.
    static bool LoadAnimated(string name, int id)
    {
        byte[]? data = CursorBytes(name + ".ani");
        if (data == null) return false;
        string temp = Path.Combine(Path.GetTempPath(), "mcp-" + Guid.NewGuid().ToString("N") + ".ani");
        try
        {
            File.WriteAllBytes(temp, data);
            IntPtr cursor = LoadCursorFromFile(temp);
            if (cursor == IntPtr.Zero) return false;
            if (!SetSystemCursor(cursor, id)) { DestroyCursor(cursor); return false; }
            return true;
        }
        catch { return false; }
        finally { try { if (File.Exists(temp)) File.Delete(temp); } catch { } }
    }

    // Cat paw pointer: an animated system cursor used when the user prefers a paw over the fish.
    static Bitmap? pawImage;
    static int pawHotX, pawHotY;

    public static Bitmap? PawImage { get { EnsurePaw(); return pawImage; } }
    public static int PawHotX { get { EnsurePaw(); return pawHotX; } }
    public static int PawHotY { get { EnsurePaw(); return pawHotY; } }

    static void EnsurePaw()
    {
        if (pawImage != null) return;
        pawImage = FishArt.RenderPaw(CursorScale);
        pawHotX = (int)(pawImage.Width * 0.16f);
        pawHotY = (int)(pawImage.Height * 0.30f);
    }

    // Last failure while installing the paw cursor; empty means the last call succeeded.
    public static string PawError = "";
    public static string CompositeError = "";

    public static void ApplyPaw()
    {
        try
        {
            EnsurePaw();
            ApplyPawFrame(pawImage!);
        }
        catch (Exception ex) { PawError = ex.Message; throw; }
    }

    // Installs one paw animation frame as the system pointer for the roles that show up in daily use.
    public static void ApplyPawFrame(Bitmap frame)
    {
        var failed = new List<string>();
        int replaced = SetCursorSlots(frame, pawHotX, pawHotY, PawIds, failed);
        if (replaced == 0) throw new Exception("无法设置 Windows 指针");
        PawError = string.Join(" | ", failed);
        mode = 4;
    }

    // The busy slot carries a slowly spinning paw: an application that asks for the standard
    // spinner shows the cat instead.
    public static void ApplyWaitSlot(Bitmap frame)
    {
        var failed = new List<string>();
        IntPtr shown = InstallCursor(frame, pawHotX, pawHotY, WaitSlot, failed);
        if (shown == IntPtr.Zero) return;
        lock (WaitHandles)
        {
            WaitHandles.Enqueue(shown);
            while (WaitHandles.Count > 8) WaitHandles.Dequeue();
        }
    }

    // True when the pointer is showing the busy slot, which means an application is loading.
    public static bool CursorIsWaitSlot(IntPtr cursor)
    {
        if (cursor == IntPtr.Zero) return false;
        lock (WaitHandles)
            foreach (IntPtr handle in WaitHandles)
                if (handle == cursor) return true;
        return false;
    }

    // SetSystemCursor takes the cursor handle over: the first slot it receives a handle accepts it,
    // every later call with the same handle fails. So each slot gets its own copy of the image, and
    // the handle is destroyed here only when the system did not take it over.
    static bool? systemKeepsHandle;



    // Installs one cursor bitmap into a list of system cursor slots and reports the slots that failed.
    static int SetCursorSlots(Bitmap bitmap, int hotX, int hotY, int[] ids, List<string> failed)
    {
        int replaced = 0;
        foreach (int id in ids)
        {
            if (InstallCursor(bitmap, hotX, hotY, id, failed) != IntPtr.Zero) replaced++;
        }
        return replaced;
    }

    // Installs one cursor image in a single system slot and returns the handle the system now shows
    // for that slot, so a busy application can be recognised later.
    static IntPtr InstallCursor(Bitmap bitmap, int hotX, int hotY, int id, List<string> failed)
    {
        IntPtr cursor = CreateCursorFromBitmap(bitmap, hotX, hotY);
        if (!SetSystemCursor(cursor, id))
        {
            failed.Add(id + "=" + Marshal.GetLastWin32Error());
            DestroyIcon(cursor);
            return IntPtr.Zero;
        }
        if (systemKeepsHandle == null)
        {
            // Probe once whether the system keeps the handle: a consumed handle cannot be installed
            // in a second slot, so the second call tells the two cases apart.
            IntPtr probe = CreateCursorFromBitmap(bitmap, hotX, hotY);
            SetSystemCursor(probe, id);
            bool second = SetSystemCursor(probe, id == 32512 ? 32513 : 32512);
            systemKeepsHandle = !second;
            if (systemKeepsHandle == false) DestroyIcon(probe);
        }
        if (systemKeepsHandle == false) DestroyIcon(cursor);
        // The system shows its own copy of the image; that is the handle an application receives.
        return LoadCursor(IntPtr.Zero, (IntPtr)id);
    }

    // The paw takes over every system cursor slot that exists on this Windows build, so links,
    // text fields and resize handles all show the cat paw. The busy slot is the exception: it keeps
    // a slowly spinning paw of its own, so an application that shows the standard spinner shows the
    // cat instead of a plain spinner.
    const int WaitSlot = 32514;
    static readonly int[] AllCursorIds = EnumerateCursorIds();
    static readonly int[] PawIds = PawIdsWithoutWait();
    static readonly IntPtr OriginalWait = LoadCursor(IntPtr.Zero, (IntPtr)WaitSlot);
    static readonly Queue<IntPtr> WaitHandles = new();

    static int[] EnumerateCursorIds()
    {
        var ids = new List<int>();
        for (int id = 32512; id <= 32530; id++) if (LoadCursor(IntPtr.Zero, (IntPtr)id) != IntPtr.Zero) ids.Add(id);
        for (int id = 32638; id <= 32651; id++) if (LoadCursor(IntPtr.Zero, (IntPtr)id) != IntPtr.Zero) ids.Add(id);
        return ids.ToArray();
    }

    static int[] PawIdsWithoutWait()
    {
        var ids = new List<int>();
        foreach (int id in AllCursorIds) if (id != WaitSlot) ids.Add(id);
        return ids.ToArray();
    }

    // Animated composite cursor (fish + animal) used while the pointer is over a higher-band shell
    // surface (Start menu, taskbar, flyouts) that no topmost window can paint above. The cursor is built
    // straight from a 32 bit DIB: an icon handle from Bitmap.GetHicon() cannot be used as a cursor once it
    // grows past 256 pixels, and the animal can be further away than that.
    public static void ApplyComposite(Bitmap bitmap, int hotX, int hotY)
    {
        var failed = new List<string>();
        int replaced = SetCursorSlots(bitmap, hotX, hotY, CompositeIds, failed);
        if (replaced == 0) throw new Exception("无法设置 Windows 指针");
        CompositeError = string.Join(" | ", failed);
        mode = 3;
    }

    // Builds a cursor straight from a 32 bit DIB: an icon handle from Bitmap.GetHicon() cannot be used
    // as a cursor once it grows past 256 pixels.
    static IntPtr CreateCursorFromBitmap(Bitmap bitmap, int hotX, int hotY)
    {
        int w = bitmap.Width, h = bitmap.Height;
        var info32 = new BitmapInfo
        {
            bmiHeader = new BitmapInfoHeader
            {
                biSize = Marshal.SizeOf<BitmapInfoHeader>(), biWidth = w, biHeight = -h,
                biPlanes = 1, biBitCount = 32, biCompression = 0
            }
        };
        IntPtr bits;
        IntPtr color = CreateDIBSection(IntPtr.Zero, ref info32, 0, out bits, IntPtr.Zero, 0);
        if (color == IntPtr.Zero) throw new Exception("无法创建光标位图");
        IntPtr mask = IntPtr.Zero, cursor = IntPtr.Zero;
        try
        {
            var data = bitmap.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                byte[] row = new byte[w * 4];
                for (int y = 0; y < h; y++)
                {
                    Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, w * 4);
                    Marshal.Copy(row, 0, bits + y * w * 4, w * 4);
                }
            }
            finally { bitmap.UnlockBits(data); }
            int stride = ((w + 15) / 16) * 2;
            mask = CreateBitmap(w, h, 1, 1, new byte[stride * h]);
            var info = new IconInfo { fIcon = 0, x = hotX, y = hotY, mask = mask, color = color };
            cursor = CreateIconIndirect(ref info);
            if (cursor == IntPtr.Zero) throw new Exception("无法创建光标 " + Marshal.GetLastWin32Error());
            return cursor;
        }
        finally
        {
            if (mask != IntPtr.Zero) DeleteObject(mask);
            DeleteObject(color);
        }
    }

    static readonly int[] CompositeIds = { 32512, 32513, WaitSlot };

    // Some Windows builds reject individual scheme slots (e.g. 32640); keep going and only
    // fail when not a single slot could be replaced.
    static void ReplaceAll(Action<int> apply)
    {
        Exception? firstError = null;
        int replaced = 0;
        foreach (int id in CursorIds)
        {
            try { apply(id); replaced++; }
            catch (Exception ex) { firstError ??= ex; }
        }
        if (replaced == 0) throw firstError ?? new Exception("无法设置 Windows 指针");
    }

    static FishState StaticStateFor(int id) => id switch
    {
        32513 => FishState.Typing,
        32514 => FishState.Busy,
        32649 => FishState.Interactive,
        _ => FishState.Normal
    };

    public static CursorRole RoleFor(IntPtr cursor)
    {
        if (cursor == IntPtr.Zero) return CursorRole.Normal;
        if (cursor == WaitHandle || cursor == OriginalWait) return CursorRole.Busy;
        if (CursorIsWaitSlot(cursor)) return CursorRole.Busy;
        if (cursor == HandHandle) return CursorRole.Hand;
        if (cursor == IBeamHandle) return CursorRole.Typing;
        return CursorRole.Normal;
    }

    public static bool QueryPointer(out CursorRole role)
    {
        role = CursorRole.Normal;
        var info = new CursorInfo { cbSize = Marshal.SizeOf<CursorInfo>() };
        if (!GetCursorInfo(ref info)) return false;
        // CURSOR_SHOWING: applications hide the pointer (video playback, games) and the fish must hide too.
        if ((info.flags & 1) == 0 || info.hCursor == IntPtr.Zero) return false;
        role = RoleFor(info.hCursor);
        return true;
    }

    static IntPtr StaticTemplate(FishState state)
    {
        if (staticTemplates.TryGetValue(state, out IntPtr icon)) return icon;
        using var bitmap = FishArt.RenderStatic(state, CursorScale);
        icon = bitmap.GetHicon();
        if (icon == IntPtr.Zero) throw new Exception("无法绘制小鱼指针");
        staticTemplates[state] = icon;
        return icon;
    }

    static IntPtr BlankTemplate()
    {
        if (blankTemplate != IntPtr.Zero) return blankTemplate;
        int size = CursorSize;
        int stride = (size + 15) / 16 * 2;
        var mask = new byte[stride * size];
        for (int i = 0; i < mask.Length; i++) mask[i] = 0xFF; // AND = 1, XOR = 0: leave the screen untouched
        IntPtr hMask = CreateBitmap(size, size, 1, 1, mask);
        var header = new BitmapInfoHeader
        {
            biSize = Marshal.SizeOf<BitmapInfoHeader>(), biWidth = size, biHeight = size,
            biPlanes = 1, biBitCount = 32, biCompression = 0
        };
        var info = new BitmapInfo { bmiHeader = header };
        IntPtr hColor = CreateDIBSection(IntPtr.Zero, ref info, 0, out _, IntPtr.Zero, 0);
        var iconInfo = new IconInfo { fIcon = 0, x = 0, y = 0, mask = hMask, color = hColor };
        IntPtr cursor = CreateIconIndirect(ref iconInfo);
        DeleteObject(hMask);
        DeleteObject(hColor);
        if (cursor == IntPtr.Zero) throw new Exception("无法创建透明指针");
        blankTemplate = cursor;
        return cursor;
    }

    static void SetCursor(IntPtr icon, int x, int y, int id)
    {
        if (!GetIconInfo(icon, out var info)) throw new Exception("无法读取指针图像");
        try
        {
            info.fIcon = 0;
            info.x = x;
            info.y = y;
            // SetSystemCursor consumes each handle.
            IntPtr cursor = CreateIconIndirect(ref info);
            if (cursor == IntPtr.Zero || !SetSystemCursor(cursor, id))
                throw new Exception("无法设置 Windows 指针");
        }
        finally { DeleteObject(info.mask); DeleteObject(info.color); }
    }

    // Reads one system cursor slot back into a bitmap. 32 bit cursors carry their own alpha,
    // older ones need the 1 bit AND mask to know which pixels are visible.
    public static string LastReadError = "";

    // Reads a system cursor slot back into a bitmap. GetObject and GetDIBits refuse the colour
    // bitmap of a cursor, so the image is copied into a memory device instead; the visible area is
    // found by scanning for non black pixels.
    static bool ReadCursor(int id, out Bitmap bitmap, out int visible)
    {
        bitmap = null!;
        visible = 0;
        LastReadError = "";
        IntPtr cursor = LoadCursor(IntPtr.Zero, (IntPtr)id);
        if (cursor == IntPtr.Zero) { LastReadError = "没有指针"; return false; }
        IntPtr copy = CopyIcon(cursor);
        if (copy == IntPtr.Zero) { LastReadError = "CopyIcon 失败"; return false; }
        const int size = 128;
        IntPtr srcDc = CreateCompatibleDC(IntPtr.Zero);
        IntPtr dstDc = CreateCompatibleDC(IntPtr.Zero);
        IntPtr oldSrc = IntPtr.Zero, oldDst = IntPtr.Zero, dib = IntPtr.Zero, bits = IntPtr.Zero;
        try
        {
            if (!GetIconInfo(copy, out var info) || info.color == IntPtr.Zero) { LastReadError = "GetIconInfo 失败"; return false; }
            oldSrc = SelectObject(srcDc, info.color);
            var header = new BitmapInfo
            {
                bmiHeader = new BitmapInfoHeader
                {
                    biSize = 40, biWidth = size, biHeight = -size, biPlanes = 1, biBitCount = 32, biCompression = 0
                }
            };

            dib = CreateDIBSection(IntPtr.Zero, ref header, 0, out bits, IntPtr.Zero, 0);
            if (dib == IntPtr.Zero) { LastReadError = "创建位图失败"; return false; }
            oldDst = SelectObject(dstDc, dib);
            if (!BitBlt(dstDc, 0, 0, size, size, srcDc, 0, 0, 0x00CC0020)) { LastReadError = "BitBlt 失败"; return false; }
            byte[] pixels = new byte[size * size * 4];
            Marshal.Copy(bits, pixels, 0, pixels.Length);
            // Older cursors keep their shape in the 1 bit mask and leave the colour bitmap empty.
            byte[]? maskPixels = null;
            if (info.mask != IntPtr.Zero)
            {
                IntPtr maskSrcDc = CreateCompatibleDC(IntPtr.Zero);
                IntPtr maskDstDc = CreateCompatibleDC(IntPtr.Zero);
                IntPtr maskDib = IntPtr.Zero, maskBits = IntPtr.Zero, oldMask = IntPtr.Zero, oldMaskDst = IntPtr.Zero;
                try
                {
                    oldMask = SelectObject(maskSrcDc, info.mask);
                    maskDib = CreateDIBSection(IntPtr.Zero, ref header, 0, out maskBits, IntPtr.Zero, 0);
                    if (maskDib != IntPtr.Zero)
                    {
                        oldMaskDst = SelectObject(maskDstDc, maskDib);
                        if (BitBlt(maskDstDc, 0, 0, size, size, maskSrcDc, 0, 0, 0x00CC0020))
                        {
                            maskPixels = new byte[size * size * 4];
                            Marshal.Copy(maskBits, maskPixels, 0, maskPixels.Length);
                        }
                    }
                }
                finally
                {
                    if (oldMaskDst != IntPtr.Zero) SelectObject(maskDstDc, oldMaskDst);
                    if (oldMask != IntPtr.Zero) SelectObject(maskSrcDc, oldMask);
                    if (maskDib != IntPtr.Zero) DeleteObject(maskDib);
                    if (maskSrcDc != IntPtr.Zero) DeleteDC(maskSrcDc);
                    if (maskDstDc != IntPtr.Zero) DeleteDC(maskDstDc);
                }
            }
            int minX = size, minY = size, maxX = -1, maxY = -1;
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    int i = (y * size + x) * 4;
                    bool ink = pixels[i] != 0 || pixels[i + 1] != 0 || pixels[i + 2] != 0;
                    bool shape = maskPixels != null && (maskPixels[i] != 0 || maskPixels[i + 1] != 0 || maskPixels[i + 2] != 0);
                    if (!ink && !shape) continue;
                    if (x < minX) minX = x;
                    if (y < minY) minY = y;
                    if (x > maxX) maxX = x;
                    if (y > maxY) maxY = y;
                }
            if (maxX < 0) { LastReadError = "空位图"; return false; }
            int w = maxX - minX + 1, h = maxY - minY + 1;
            var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                    {
                        int i = ((y + minY) * size + (x + minX)) * 4;
                        int b = pixels[i], g = pixels[i + 1], r = pixels[i + 2];
                        bool shape = maskPixels != null && (maskPixels[i] != 0 || maskPixels[i + 1] != 0 || maskPixels[i + 2] != 0);
                        if (r == 0 && g == 0 && b == 0) { r = g = b = 255; }
                        Marshal.Copy(new byte[] { (byte)b, (byte)g, (byte)r, 255 }, 0, data.Scan0 + y * data.Stride + x * 4, 4);
                    }
            }
            finally { bmp.UnlockBits(data); }
            visible = w * h;
            bitmap = bmp;
            return true;
        }
        catch (Exception ex) { LastReadError = ex.Message; return false; }
        finally
        {
            if (oldDst != IntPtr.Zero) SelectObject(dstDc, oldDst);
            if (oldSrc != IntPtr.Zero) SelectObject(srcDc, oldSrc);
            if (dib != IntPtr.Zero) DeleteObject(dib);
            if (srcDc != IntPtr.Zero) DeleteDC(srcDc);
            if (dstDc != IntPtr.Zero) DeleteDC(dstDc);
            DestroyIcon(copy);
        }
    }

    // Copies a system cursor slot back into a PNG so the image that Windows really shows can be
    // inspected instead of guessing from the drawing code.
    public static string DumpCursor(int id, string path)
    {
        try
        {
            if (!ReadCursor(id, out var bmp, out int visible)) return "slot " + id + ": 读取失败(" + LastReadError + ")";
            int w = bmp.Width, h = bmp.Height;
            using (bmp) { bmp.Save(path, ImageFormat.Png); }
            return "slot " + id + ": " + w + "x" + h + " 可见像素=" + visible + " -> " + Path.GetFileName(path);
        }
        catch (Exception ex) { return "slot " + id + ": " + ex.Message; }
    }

    // Draws the cursor that Windows shows for a slot onto a magenta background. Reading the pixels
    // of a cursor bitmap is useless: the colour bitmap of a legacy cursor is empty and the AND mask
    // only marks the transparent pixels, so both the blank cursor and the real arrow look identical.
    // DrawIconEx paints the cursor the way Windows does, and the painted pixels are counted.
    public static string DrawCursorSlot(int id, string path)
    {
        IntPtr cursor = LoadCursor(IntPtr.Zero, (IntPtr)id);
        if (cursor == IntPtr.Zero) return "slot " + id + ": 没有指针";
        string res = DrawCursorHandle(cursor, path, out byte[] pixels);
        return "slot " + id + ": " + res;
    }

    // Loads a cursor file (the user's own scheme, for example) so it can be painted next to the
    // cursor that Windows currently shows.
    [DllImport("user32", EntryPoint = "LoadCursorFromFileW", CharSet = CharSet.Unicode)] static extern IntPtr LoadCursorFromFile(string file);
    public static string DrawCursorFile(string file, string path)
    {
        IntPtr cursor = LoadCursorFromFile(file);
        if (cursor == IntPtr.Zero) return "文件 " + Path.GetFileName(file) + ": 载入失败";
        string res = DrawCursorHandle(cursor, path, out byte[] pixels);
        return "方案 " + Path.GetFileName(file) + ": " + res;
    }

    // Paints one cursor handle on a magenta background and returns the painted pixels.
    static string DrawCursorHandle(IntPtr cursor, string path, out byte[] pixels)
    {
        const int size = 64, pad = 12;
        IntPtr dc = CreateCompatibleDC(IntPtr.Zero);
        IntPtr dib = IntPtr.Zero, bits = IntPtr.Zero, old = IntPtr.Zero;
        try
        {
            var header = new BitmapInfo
            {
                bmiHeader = new BitmapInfoHeader
                {
                    biSize = 40, biWidth = size, biHeight = -size, biPlanes = 1, biBitCount = 32, biCompression = 0
                }
            };
            dib = CreateDIBSection(IntPtr.Zero, ref header, 0, out bits, IntPtr.Zero, 0);
            if (dib == IntPtr.Zero) { pixels = Array.Empty<byte>(); return "创建位图失败"; }
            old = SelectObject(dc, dib);
            for (int i = 0; i < size * size; i++)
            {
                Marshal.WriteByte(bits, i * 4 + 0, 255); // B
                Marshal.WriteByte(bits, i * 4 + 1, 0);   // G
                Marshal.WriteByte(bits, i * 4 + 2, 255); // R
                Marshal.WriteByte(bits, i * 4 + 3, 255); // A
            }
            if (!DrawIconEx(dc, pad, pad, cursor, 32, 32, 0, IntPtr.Zero, 0x0003))
            { pixels = Array.Empty<byte>(); return "DrawIconEx 失败 " + Marshal.GetLastWin32Error(); }
            pixels = new byte[size * size * 4];
            Marshal.Copy(bits, pixels, 0, pixels.Length);
            int ink = 0;
            for (int i = 0; i < size * size; i++)
            {
                int b = pixels[i * 4], g = pixels[i * 4 + 1], r = pixels[i * 4 + 2];
                if (Math.Abs(r - 255) > 24 || g > 24 || Math.Abs(b - 255) > 24) ink++;
            }
            using (var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb))
            {
                var data = bmp.LockBits(new Rectangle(0, 0, size, size), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                try { Marshal.Copy(pixels, 0, data.Scan0, pixels.Length); }
                finally { bmp.UnlockBits(data); }
                if (path.Length > 0) bmp.Save(path, ImageFormat.Png);
            }
            return "绘制像素=" + ink + " -> " + Path.GetFileName(path);
        }
        catch (Exception ex) { pixels = Array.Empty<byte>(); return ex.Message; }
        finally
        {
            if (old != IntPtr.Zero) SelectObject(dc, old);
            if (dib != IntPtr.Zero) DeleteObject(dib);
            if (dc != IntPtr.Zero) DeleteDC(dc);
        }
    }

    // Painted pixels of a system slot and of a cursor file, so the live pointer can be compared
    // with the user's own scheme.
    public static byte[] PaintedSlotPixels(int id)
    {
        IntPtr cursor = LoadCursor(IntPtr.Zero, (IntPtr)id);
        if (cursor == IntPtr.Zero) return Array.Empty<byte>();
        DrawCursorHandle(cursor, "", out byte[] pixels);
        return pixels;
    }

    public static byte[] PaintedFilePixels(string file)
    {
        IntPtr cursor = LoadCursorFromFile(file);
        if (cursor == IntPtr.Zero) return Array.Empty<byte>();
        DrawCursorHandle(cursor, "", out byte[] pixels);
        return pixels;
    }

    // Paints every candidate cursor slot into one sheet, so the real meaning of each id can be seen.
    public static string DumpCursorGrid(string path, int[] ids)
    {
        try
        {
            const int cell = 52, label = 16, cols = 10;
            int rows = (ids.Length + cols - 1) / cols;
            using var sheet = new Bitmap(cols * cell, rows * (cell + label), PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(sheet);
            g.Clear(Color.FromArgb(255, 35, 35, 40));
            using var font = new Font("Consolas", 9);
            using var box = new Pen(Color.FromArgb(255, 80, 80, 90));
            for (int i = 0; i < ids.Length; i++)
            {
                int cx = (i % cols) * cell, cy = (i / cols) * (cell + label);
                g.DrawRectangle(box, cx, cy, cell - 1, cell + label - 1);
                if (ReadCursor(ids[i], out var bmp, out _))
                {
                    using (bmp) g.DrawImage(bmp, cx + (cell - bmp.Width) / 2, cy + (cell - bmp.Height) / 2);
                }
                else { g.DrawString("x", font, Brushes.Red, cx + 3, cy + 3); }
                g.DrawString(ids[i].ToString(), font, Brushes.White, cx + 3, cy + cell);
            }
            sheet.Save(path, ImageFormat.Png);
            return "grid -> " + Path.GetFileName(path);
        }
        catch (Exception ex) { return "grid failed: " + ex.Message; }
    }
}
