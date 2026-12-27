using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

internal enum FishState { Normal = 0, Interactive = 1, Typing = 2, Busy = 3, Swim = 4 }

// Pointer styles of the paw cursor.
internal enum PawState { Idle, Scroll, PressLeft, PressRight, Typing, Busy }

internal sealed class FishFrameSet
{
    public int Width, Height, HotX, HotY;
    public float Scale;
    public byte[][] Normal = Array.Empty<byte[]>();
    public byte[][] Interactive = Array.Empty<byte[]>();
    public byte[][] Typing = Array.Empty<byte[]>();
    public byte[][] Busy = Array.Empty<byte[]>();
    public byte[][] Swim = Array.Empty<byte[]>();

    public byte[][] Get(FishState state) => state switch
    {
        FishState.Interactive => Interactive,
        FishState.Typing => Typing,
        FishState.Busy => Busy,
        FishState.Swim => Swim,
        _ => Normal
    };
    public int Count(FishState state) => Get(state).Length;
}

// The fish traced straight from the reference sheet: flat slate-blue body #A7B7C4, darker
// fins #8CA0B0, solid charcoal eye #2B2A29, no sticker outline. It swims at 45 degrees with
// the nose at the upper-left (the nose tip is the pointer hotspot) and the tail at the
// lower-right. Logical units are reference pixels / 10.5 so the proportions match the art.
internal static class FishArt
{
    public const float ArtScale = 1.05f;
    // Frame box in drawing units relative to the nose hotspot.
    public const float MinX = -4f, MinY = -18f, MaxX = 54f, MaxY = 56f;
    public const float HotX = -MinX, HotY = -MinY;

    public const float BaseTilt = 45f;
    public const float EyeX = 7.14f, EyeY = 0.29f;
    public const float EyeRadius = 1.74f;
    public const float SocketRadius = 2.5f;
    public const float PupilRadius = 1.1f;
    public const float OrbitRadius = 1.25f;

    public const int FrameMs = 17; // 60 fps animation loop

    public const int NormalFrames = 54;
    public const int InteractiveFrames = 36;
    public const int TypingFrames = 48;
    public const int BusyFrames = 36;
    public const int SwimFrames = 30;

    static readonly Color BodyColor = Color.FromArgb(0xA7, 0xB7, 0xC4);
    static readonly Color FinColor = Color.FromArgb(0x8C, 0xA0, 0xB0);
    static readonly Color EyeColor = Color.FromArgb(0x2B, 0x2A, 0x29);
    static readonly Color SocketColor = Color.FromArgb(0xEA, 0xF0, 0xF4);
    static readonly Color SocketRim = Color.FromArgb(0x78, 0x8C, 0x9B);
    static readonly Color DropletFill = Color.FromArgb(0xC7, 0xCC, 0xD1);
    static readonly Color DropletRim = Color.FromArgb(0x96, 0x9D, 0xA5);

    const float TailPivotX = 34.2f, TailPivotY = 2.3f;
    const float DorsalPivotX = 21.8f, DorsalPivotY = -5.5f;
    const float PelvicPivotX = 18.5f, PelvicPivotY = 8.8f;

    public static int Frames(FishState state) => state switch
    {
        FishState.Interactive => InteractiveFrames,
        FishState.Typing => TypingFrames,
        FishState.Busy => BusyFrames,
        FishState.Swim => SwimFrames,
        _ => NormalFrames
    };

    public static int PixelWidth(float cursorScale) => (int)Math.Ceiling((MaxX - MinX) * cursorScale * ArtScale);
    public static int PixelHeight(float cursorScale) => (int)Math.Ceiling((MaxY - MinY) * cursorScale * ArtScale);
    public static int PixelHotX(float cursorScale) => (int)Math.Round(HotX * cursorScale * ArtScale);
    public static int PixelHotY(float cursorScale) => (int)Math.Round(HotY * cursorScale * ArtScale);
    public static float PixelScale(float cursorScale) => cursorScale * ArtScale;

    public static float StaticTime(FishState state) => state switch
    {
        FishState.Interactive => 0.15f,
        FishState.Typing => 0.24f,
        FishState.Busy => 0.25f,
        FishState.Swim => 0.33f,
        _ => 0.22f
    };

    public static FishFrameSet RenderAll(float scale)
    {
        int w = PixelWidth(scale), h = PixelHeight(scale);
        var set = new FishFrameSet
        {
            Width = w, Height = h, Scale = scale,
            HotX = PixelHotX(scale), HotY = PixelHotY(scale)
        };
        float art = scale * ArtScale;
        using var bmp = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(bmp);
        foreach (FishState state in new[] { FishState.Normal, FishState.Interactive, FishState.Typing, FishState.Busy, FishState.Swim })
        {
            int n = Frames(state);
            var frames = new byte[n][];
            for (int i = 0; i < n; i++)
            {
                g.ResetTransform();
                g.CompositingMode = CompositingMode.SourceOver;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.Clear(Color.FromArgb(0, 0, 0, 0));
                g.TranslateTransform(set.HotX, set.HotY);
                g.ScaleTransform(art, art);
                DrawScene(g, state, i / (float)n);
                var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
                var pixels = new byte[w * h * 4];
                for (int y = 0; y < h; y++)
                    Marshal.Copy(data.Scan0 + y * data.Stride, pixels, y * w * 4, w * 4);
                bmp.UnlockBits(data);
                frames[i] = pixels;
            }
            switch (state)
            {
                case FishState.Interactive: set.Interactive = frames; break;
                case FishState.Typing: set.Typing = frames; break;
                case FishState.Busy: set.Busy = frames; break;
                case FishState.Swim: set.Swim = frames; break;
                default: set.Normal = frames; break;
            }
        }
        return set;
    }

    // Single straight-alpha bitmap for the static fallback system cursors.
    public static Bitmap RenderStatic(FishState state, float scale)
    {
        int w = PixelWidth(scale), h = PixelHeight(scale);
        var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.Clear(Color.FromArgb(0, 0, 0, 0));
        g.TranslateTransform(PixelHotX(scale), PixelHotY(scale));
        float art = scale * ArtScale;
        g.ScaleTransform(art, art);
        DrawScene(g, state, StaticTime(state));
        return bmp;
    }

    // A cat paw print used as an alternative system pointer style: one solid cream shape with pink
    // pads, tilted 30 degrees to the left. The paw animates for scrolling, mouse clicks, typing and
    // the busy/loading state.
    public static Bitmap RenderPaw(float scale, PawState state = PawState.Idle, float phase = 0)
    {
        int size = Math.Max(28, (int)Math.Round(34 * scale));
        int big = size * 2;
        using var shape = new Bitmap(big, big, PixelFormat.Format32bppArgb);
        using (var sg = Graphics.FromImage(shape))
        {
            sg.SmoothingMode = SmoothingMode.AntiAlias;
            sg.PixelOffsetMode = PixelOffsetMode.HighQuality;
            sg.Clear(Color.Transparent);
            float u = size / 34f;
            float ox = size, oy = size;
            using var edge = new SolidBrush(Color.FromArgb(255, 213, 179, 133));
            using var fur = new SolidBrush(Color.FromArgb(255, 247, 230, 199));
            using var pad = new SolidBrush(Color.FromArgb(255, 246, 170, 190));
            // One palm and four overlapping toes: the paw is a single filled shape without gaps.
            var main = new RectangleF(7.0f * u + ox, 12.4f * u + oy, 17.8f * u, 14.4f * u);
            var toes = new[]
            {
                new RectangleF(5.8f * u + ox, 9.2f * u + oy, 6.2f * u, 6.4f * u),
                new RectangleF(10.4f * u + ox, 6.4f * u + oy, 6.4f * u, 6.6f * u),
                new RectangleF(16.0f * u + ox, 7.0f * u + oy, 6.4f * u, 6.6f * u),
                new RectangleF(21.4f * u + ox, 10.2f * u + oy, 6.0f * u, 6.2f * u),
            };
            // A slightly enlarged pass first, so a cream rim shows around the whole paw.
            sg.FillEllipse(edge, main.X - 1.4f, main.Y - 1.4f, main.Width + 2.8f, main.Height + 2.8f);
            foreach (var t in toes) sg.FillEllipse(edge, t.X - 1.4f, t.Y - 1.4f, t.Width + 2.8f, t.Height + 2.8f);
            sg.FillEllipse(fur, main.X, main.Y, main.Width, main.Height);
            foreach (var t in toes) sg.FillEllipse(fur, t.X, t.Y, t.Width, t.Height);
            // Pink pads sit well inside the cream paw.
            sg.FillEllipse(pad, 10.2f * u + ox, 15.6f * u + oy, 11.4f * u, 8.4f * u);
            sg.FillEllipse(pad, 7.0f * u + ox, 10.6f * u + oy, 3.2f * u, 3.6f * u);
            sg.FillEllipse(pad, 11.8f * u + ox, 7.8f * u + oy, 3.3f * u, 3.7f * u);
            sg.FillEllipse(pad, 17.3f * u + ox, 8.4f * u + oy, 3.3f * u, 3.7f * u);
            sg.FillEllipse(pad, 22.6f * u + ox, 11.4f * u + oy, 3.0f * u, 3.4f * u);
        }

        var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.Transparent);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.InterpolationMode = InterpolationMode.HighQualityBilinear;

        float angle = -30f, sx = 1f, sy = 1f, dx = 0f, dy = 0f;
        switch (state)
        {
            case PawState.Scroll:
                float swing = MathF.Sin(phase * MathF.PI * 2f);
                angle = -30f + 9f * swing;
                dx = 1.4f * swing;
                dy = -1.8f * swing;
                break;
            case PawState.PressLeft:
                float press = MathF.Sin(MathF.PI * Math.Clamp(phase, 0f, 1f));
                sx = 1f + 0.13f * press;
                sy = 1f - 0.17f * press;
                break;
            case PawState.PressRight:
                float press2 = MathF.Sin(MathF.PI * Math.Clamp(phase, 0f, 1f));
                sx = 1f - 0.09f * press2;
                sy = 1f - 0.13f * press2;
                angle = -30f + 7f * press2;
                break;
            case PawState.Typing:
                dy = -1.2f * MathF.Sin(phase * MathF.PI * 2f);
                break;
        }

        if (state == PawState.Scroll)
        {
            // Motion streaks behind the paw.
            using var streak = new Pen(Color.FromArgb(110, 196, 186, 170), Math.Max(1f, size / 24f));
            streak.StartCap = LineCap.Round;
            for (int i = 0; i < 3; i++)
            {
                float o = (i - 1) * size * 0.13f;
                float len = size * (0.20f + 0.05f * MathF.Sin(phase * MathF.PI * 2f + i));
                g.DrawLine(streak, size * 0.60f + o, size * 0.64f, size * 0.60f + o + len, size * 0.64f);
            }
        }

        g.TranslateTransform(size / 2f + dx, size / 2f + dy);
        g.RotateTransform(angle);
        g.ScaleTransform(sx, sy);
        g.TranslateTransform(-size / 2f, -size / 2f);
        g.DrawImage(shape, new Rectangle(-size, -size, big, big));
        g.ResetTransform();

        if (state == PawState.Typing)
        {
            // A blinking caret next to the paw while the user types.
            if (phase < 0.5f)
            {
                using var caret = new SolidBrush(Color.FromArgb(205, 70, 70, 78));
                float w = Math.Max(1.2f, size / 24f);
                g.FillRectangle(caret, size * 0.80f, size * 0.32f, w, size * 0.30f);
            }
        }
        else if (state == PawState.Busy)
        {
            // A small spinner around the paw for the busy/loading state.
            using var spin = new Pen(Color.FromArgb(205, 92, 140, 196), Math.Max(1.4f, size / 18f));
            spin.StartCap = LineCap.Round;
            float r = size * 0.40f;
            float start = phase * 360f;
            g.DrawArc(spin, size / 2f - r, size / 2f - r, r * 2, r * 2, start, 110f);
            using var spin2 = new Pen(Color.FromArgb(105, 92, 140, 196), Math.Max(1f, size / 26f));
            g.DrawArc(spin2, size / 2f - r, size / 2f - r, r * 2, r * 2, start + 130f, 70f);
        }
        return bmp;
    }

    // Draws the fish with the nose at local (0,0); the caller has already set scale/translation.
    public static void DrawScene(Graphics g, FishState state, float t)
    {
        t -= (float)Math.Floor(t);
        float phase = t * MathF.PI * 2f;
        float tilt, tail, fin, blink = 0;
        switch (state)
        {
            case FishState.Interactive:
                tilt = BaseTilt + 3.5f * MathF.Sin(phase);
                tail = 17f * MathF.Sin(phase * 2f + 0.5f);
                fin = 4f * MathF.Sin(phase * 2f);
                break;
            case FishState.Typing:
                tilt = BaseTilt + 1.2f * MathF.Sin(phase);
                tail = 7.5f * MathF.Sin(phase + 0.4f);
                fin = 2f * MathF.Sin(phase);
                break;
            case FishState.Busy:
                tilt = BaseTilt + 2.2f * MathF.Sin(phase * 2f);
                tail = 12f * MathF.Sin(phase * 2f + 0.7f);
                fin = 3f * MathF.Sin(phase * 2f);
                break;
            case FishState.Swim:
                tilt = BaseTilt + 4.5f * MathF.Sin(phase);
                tail = 24f * MathF.Sin(phase * 2f + 0.3f);
                fin = 5f * MathF.Sin(phase * 2f);
                break;
            default:
                tilt = BaseTilt + 2.4f * MathF.Sin(phase);
                tail = 13f * MathF.Sin(phase + 0.6f) + 2.5f * MathF.Sin(phase * 2f);
                fin = 3f * MathF.Sin(phase + 0.8f);
                blink = (t > 0.80f && t < 0.86f) ? 1f : 0f;
                break;
        }

        var saved = g.Save();
        g.RotateTransform(tilt);

        using var tailPath = TailPath();
        using var dorsalPath = DorsalPath();
        using var pelvicPath = PelvicPath();
        using var bodyPath = BodyPath();
        using var finBrush = new SolidBrush(FinColor);
        using var bodyBrush = new SolidBrush(BodyColor);

        // Flat fills only, fins tucked behind the body, exactly like the reference sheet.
        DrawTail(g, g2 => g2.FillPath(finBrush, tailPath), tail);
        DrawFin(g, dorsalPath, DorsalPivotX, DorsalPivotY, fin, g2 => g2.FillPath(finBrush, dorsalPath));
        DrawFin(g, pelvicPath, PelvicPivotX, PelvicPivotY, -fin, g2 => g2.FillPath(finBrush, pelvicPath));
        g.FillPath(bodyBrush, bodyPath);

        if (state == FishState.Busy) DrawBusyEye(g, t);
        else if (state != FishState.Typing) DrawNormalEye(g, blink);

        g.Restore(saved);

        if (state == FishState.Typing)
        {
            float radians = tilt * MathF.PI / 180f;
            float ex = EyeX * MathF.Cos(radians) - EyeY * MathF.Sin(radians);
            float ey = EyeX * MathF.Sin(radians) + EyeY * MathF.Cos(radians);
            DrawQuestionEye(g, phase, ex, ey);
        }
        else if (state == FishState.Interactive) DrawInteractiveSplash(g, t);
        else if (state == FishState.Swim) DrawSwimWake(g, t);
    }

    static void DrawTail(Graphics g, Action<Graphics> draw, float angle)
    {
        var st = g.Save();
        g.TranslateTransform(TailPivotX, TailPivotY);
        g.RotateTransform(angle);
        g.TranslateTransform(-TailPivotX, -TailPivotY);
        draw(g);
        g.Restore(st);
    }

    static void DrawFin(Graphics g, GraphicsPath path, float cx, float cy, float angle, Action<Graphics> draw)
    {
        var st = g.Save();
        g.TranslateTransform(cx, cy);
        g.RotateTransform(angle);
        g.TranslateTransform(-cx, -cy);
        draw(g);
        g.Restore(st);
    }

    static void DrawNormalEye(Graphics g, float blink)
    {
        using var ink = new SolidBrush(EyeColor);
        if (blink > 0f)
        {
            using var lid = new Pen(EyeColor, 1.0f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            using var path = new GraphicsPath();
            path.AddBezier(EyeX - 1.7f, EyeY - 0.15f, EyeX - 0.9f, EyeY + 0.85f, EyeX + 0.9f, EyeY + 0.85f, EyeX + 1.7f, EyeY - 0.15f);
            g.DrawPath(lid, path);
            return;
        }
        g.FillEllipse(ink, EyeX - EyeRadius, EyeY - EyeRadius, EyeRadius * 2f, EyeRadius * 2f);
    }

    // Upright question mark placed on the diagonal head so it stays readable.
    static void DrawQuestionEye(Graphics g, float phase, float cx, float cy)
    {
        float wobble = 9f * MathF.Sin(phase * 2f + 0.4f);
        float sc = 1.02f + 0.05f * MathF.Sin(phase * 2f);
        float bob = 0.3f * MathF.Sin(phase * 2f + 1.2f);
        var st = g.Save();
        g.TranslateTransform(cx, cy + bob);
        g.RotateTransform(wobble);
        g.ScaleTransform(sc, sc);
        using var pen = new Pen(EyeColor, 1.55f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        using var path = new GraphicsPath();
        path.AddBezier(-1.45f, -1.15f, -1.55f, -2.75f, 0.05f, -3.2f, 1.05f, -2.55f);
        path.AddBezier(1.05f, -2.55f, 1.9f, -1.95f, 1.75f, -0.35f, 0.6f, 0.55f);
        path.AddBezier(0.6f, 0.55f, 0.08f, 0.95f, 0.0f, 1.15f, 0.0f, 1.7f);
        g.DrawPath(pen, path);
        using var dot = new SolidBrush(EyeColor);
        g.FillEllipse(dot, -0.86f, 2.15f, 1.72f, 1.72f);
        g.Restore(st);
    }

    static void DrawBusyEye(Graphics g, float t)
    {
        float cx = EyeX, cy = EyeY;
        using (var socket = new SolidBrush(SocketColor))
            g.FillEllipse(socket, cx - SocketRadius, cy - SocketRadius, SocketRadius * 2f, SocketRadius * 2f);
        using (var rim = new Pen(SocketRim, 0.55f))
            g.DrawEllipse(rim, cx - SocketRadius + 0.275f, cy - SocketRadius + 0.275f, SocketRadius * 2f - 0.55f, SocketRadius * 2f - 0.55f);
        // One full clockwise revolution per loop; pupil stays inside the socket.
        float angle = t * MathF.PI * 2f - MathF.PI / 2f;
        float px = cx + MathF.Cos(angle) * OrbitRadius;
        float py = cy + MathF.Sin(angle) * OrbitRadius;
        using var ink = new SolidBrush(EyeColor);
        g.FillEllipse(ink, px - PupilRadius, py - PupilRadius, PupilRadius * 2f, PupilRadius * 2f);
    }

    // Three plump water droplets fanning up above the head, as in the interactive study.
    static void DrawInteractiveSplash(Graphics g, float t)
    {
        float[] angles = { -34f, 0f, 33f };
        float pivotX = 9.8f, pivotY = -0.6f;
        for (int i = 0; i < 3; i++)
        {
            float q = t + i / 3f;
            q -= MathF.Floor(q);
            float life = MathF.Pow(MathF.Sin(q * MathF.PI), 0.55f);
            if (life < 0.03f) continue;
            float a = angles[i] * MathF.PI / 180f;
            float dx = MathF.Sin(a), dy = -MathF.Cos(a);
            float near = 2.6f + 4.6f * q;
            float len = 3.0f + 4.2f * life;
            float wNear = 0.66f * (0.60f + 0.40f * life);
            float wFar = 1.50f * (0.60f + 0.40f * life);
            float x0 = pivotX + dx * near, y0 = pivotY + dy * near;
            float x1 = pivotX + dx * (near + len), y1 = pivotY + dy * (near + len);
            DrawDroplet(g, x0, y0, x1, y1, wNear, wFar, 255);
        }
    }

    static void DrawDroplet(Graphics g, float x0, float y0, float x1, float y1, float w0, float w1, int alpha)
    {
        float dx = x1 - x0, dy = y1 - y0;
        float len = MathF.Sqrt(dx * dx + dy * dy);
        if (len < 0.01f) return;
        float px = -dy / len, py = dx / len;
        var pts = new[]
        {
            new PointF(x0 + px * w0, y0 + py * w0),
            new PointF(x1 + px * w1, y1 + py * w1),
            new PointF(x1 - px * w1, y1 - py * w1),
            new PointF(x0 - px * w0, y0 - py * w0)
        };
        using var rim = new Pen(Color.FromArgb(alpha * 3 / 4, DropletRim), 0.62f) { LineJoin = LineJoin.Round };
        using var fill = new SolidBrush(Color.FromArgb(alpha, DropletFill));
        g.DrawPolygon(rim, pts);
        g.FillPolygon(fill, pts);
    }

    // Soft lozenge puffs drifting behind the tail along the down-right diagonal.
    static void DrawSwimWake(Graphics g, float t)
    {
        float sx = 27.5f, sy = 37.5f, ex = 37.0f, ey = 47.0f;
        float dirX = ex - sx, dirY = ey - sy;
        float len = MathF.Sqrt(dirX * dirX + dirY * dirY);
        float nx = dirX / len, ny = dirY / len;
        float px = -ny, py = nx;
        float baseDeg = MathF.Atan2(ny, nx) * 180f / MathF.PI;
        for (int k = 0; k < 2; k++)
        {
            float q = t + k * 0.5f;
            q -= MathF.Floor(q);
            float env = MathF.Sin(q * MathF.PI);
            if (env < 0.05f) continue;
            float side = k == 0 ? -1.0f : 1.0f;
            float cx = sx + dirX * q + px * side;
            float cy = sy + dirY * q + py * side;
            float l = 2.3f + 2.6f * env;
            float w = 0.75f + 0.85f * env;
            int alpha = (int)(255 * Math.Clamp(env * 4f, 0f, 1f));
            var st = g.Save();
            g.TranslateTransform(cx, cy);
            g.RotateTransform(baseDeg + 10f * MathF.Sin(q * MathF.PI * 2f + k));
            using var path = new GraphicsPath();
            path.AddBezier(-l, 0, -l * 0.55f, -w, l * 0.55f, -w, l, 0);
            path.AddBezier(l, 0, l * 0.55f, w, -l * 0.55f, w, -l, 0);
            path.CloseFigure();
            using var rim = new Pen(Color.FromArgb(alpha * 3 / 4, DropletRim), 0.55f) { LineJoin = LineJoin.Round };
            using var fill = new SolidBrush(Color.FromArgb(alpha, DropletFill));
            g.DrawPath(rim, path);
            g.FillPath(fill, path);
            g.Restore(st);
        }
    }

    static GraphicsPath CurvePath(PointF[] pts, float tension = 0.5f)
    {
        var p = new GraphicsPath();
        p.AddCurve(pts, tension);
        p.CloseFigure();
        return p;
    }

    // Body silhouette traced column by column from the reference side view.
    static GraphicsPath BodyPath() => CurvePath(BodyPoints);
    static GraphicsPath TailPath() => CurvePath(TailPoints, 0.4f);
    static GraphicsPath DorsalPath() => CurvePath(DorsalPoints, 0.4f);
    static GraphicsPath PelvicPath() => CurvePath(PelvicPoints, 0.4f);

    static readonly PointF[] BodyPoints =
    {
        new(0.05f, -0.05f),
        new(0.45f, -1.15f), new(1.00f, -1.78f), new(2.00f, -2.62f), new(3.00f, -3.29f),
        new(4.00f, -3.95f), new(5.00f, -4.52f), new(6.00f, -5.00f), new(7.00f, -5.29f),
        new(8.00f, -5.67f), new(9.00f, -5.86f), new(10.00f, -6.05f), new(11.00f, -6.14f),
        new(12.00f, -6.24f), new(13.00f, -6.24f), new(14.00f, -6.14f), new(15.00f, -6.05f),
        new(16.00f, -5.95f), new(17.00f, -5.76f), new(18.00f, -5.57f), new(19.00f, -5.29f),
        new(20.00f, -5.00f), new(21.00f, -4.71f), new(22.00f, -4.43f), new(23.00f, -4.14f),
        new(24.00f, -3.86f), new(25.00f, -3.48f), new(26.00f, -3.10f), new(27.00f, -2.71f),
        new(28.00f, -2.33f), new(29.00f, -1.95f), new(30.00f, -1.57f), new(31.00f, -1.10f),
        new(32.00f, -0.71f), new(33.00f, -0.33f), new(34.00f, 0.14f), new(35.00f, 0.52f),
        new(35.70f, 0.95f), new(36.20f, 1.55f), new(36.45f, 2.20f), new(36.30f, 2.85f),
        new(35.80f, 3.35f), new(35.00f, 3.95f), new(34.00f, 4.24f), new(33.00f, 4.62f),
        new(32.00f, 5.00f), new(31.00f, 5.38f), new(30.00f, 5.67f), new(29.00f, 5.95f),
        new(28.00f, 6.33f), new(27.00f, 6.62f), new(26.00f, 6.90f), new(25.00f, 7.19f),
        new(24.00f, 7.48f), new(23.00f, 7.76f), new(22.00f, 8.05f), new(21.00f, 8.20f),
        new(20.00f, 8.32f), new(19.00f, 8.42f), new(18.00f, 8.52f), new(17.00f, 8.62f),
        new(16.00f, 8.72f), new(15.00f, 8.80f), new(14.00f, 8.85f), new(13.00f, 8.81f),
        new(12.00f, 8.71f), new(11.00f, 8.62f), new(10.00f, 8.43f), new(9.00f, 8.14f),
        new(8.00f, 7.86f), new(7.00f, 7.38f), new(6.00f, 6.90f), new(5.00f, 6.33f),
        new(4.00f, 5.67f), new(3.00f, 4.71f), new(2.00f, 3.67f), new(1.20f, 2.75f),
        new(0.60f, 1.65f), new(0.15f, 0.45f)
    };

    // Big heart-shaped caudal fan with a deep notch; base extends under the peduncle.
    static readonly PointF[] TailPoints =
    {
        new(34.20f, 1.25f),
        new(35.40f, 0.62f), new(36.60f, -0.52f), new(37.80f, -1.62f), new(39.00f, -2.75f),
        new(40.40f, -3.67f), new(41.90f, -4.55f), new(43.40f, -5.25f), new(44.70f, -5.60f),
        new(45.50f, -5.52f), new(46.05f, -4.85f), new(46.15f, -4.10f), new(45.85f, -2.65f),
        new(45.30f, -1.10f), new(44.65f, 0.70f), new(44.20f, 1.60f), new(43.55f, 3.10f),
        new(43.05f, 3.65f),
        new(43.45f, 4.20f), new(44.20f, 5.05f), new(44.95f, 6.45f), new(45.40f, 7.55f),
        new(45.68f, 8.65f), new(45.72f, 9.25f), new(45.50f, 9.85f), new(45.05f, 10.28f),
        new(44.45f, 10.52f), new(43.80f, 10.45f), new(43.30f, 10.28f), new(42.60f, 9.95f),
        new(41.90f, 9.55f), new(41.10f, 9.02f), new(40.40f, 8.60f), new(39.60f, 8.05f),
        new(38.90f, 7.48f), new(38.10f, 6.71f), new(37.30f, 6.05f), new(36.60f, 5.19f),
        new(35.80f, 4.33f), new(35.00f, 3.85f), new(34.30f, 3.10f), new(33.85f, 2.60f)
    };

    // Swept-back dorsal sail sitting on the sloping back.
    static readonly PointF[] DorsalPoints =
    {
        new(15.80f, -5.20f),
        new(16.60f, -6.10f), new(17.40f, -6.60f), new(18.40f, -6.96f), new(19.40f, -7.30f),
        new(20.40f, -7.60f), new(21.40f, -7.84f), new(22.40f, -8.00f), new(23.40f, -8.08f),
        new(24.30f, -8.00f), new(24.90f, -7.70f), new(25.30f, -7.10f), new(25.50f, -6.30f),
        new(25.55f, -5.40f), new(25.45f, -4.60f), new(25.20f, -3.90f), new(24.60f, -3.00f),
        new(23.00f, -4.00f)
    };

    // Rounded belly fin hanging under the front half of the body.
    static readonly PointF[] PelvicPoints =
    {
        new(13.20f, 8.20f),
        new(13.90f, 8.95f), new(14.70f, 9.65f), new(15.60f, 10.40f), new(16.60f, 11.05f),
        new(17.60f, 11.65f), new(18.60f, 12.10f), new(19.60f, 12.40f), new(20.60f, 12.58f),
        new(21.30f, 12.60f), new(21.85f, 12.35f), new(22.15f, 11.80f), new(22.25f, 11.00f),
        new(22.25f, 10.10f), new(22.15f, 9.20f), new(21.90f, 8.40f), new(21.50f, 7.60f),
        new(19.00f, 7.60f)
    };

    public static bool IsBodyPoint(float x, float y)
    {
        using var path = BodyPath();
        return path.IsVisible(x, y);
    }
}
