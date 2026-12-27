using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;
using Orientation = System.Windows.Controls.Orientation;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using VerticalAlignment = System.Windows.VerticalAlignment;
using FontFamily = System.Windows.Media.FontFamily;

internal sealed class SkinAction
{
    public string File { get; set; } = "";
    public int Frames { get; set; } = 1;
    public double Fps { get; set; } = 8;
}

internal sealed class SkinManifest
{
    public string Name { get; set; } = "";
    public Dictionary<string, SkinAction> Actions { get; set; } = new();
}

internal static class SkinStore
{
    public static readonly (string Id, string Label)[] Actions =
    {
        ("idle", "待机"), ("walk", "走动"), ("run", "奔跑"), ("swipe", "拍击"), ("push", "推"), ("sleep", "睡觉")
    };
    public static string Dir(string folder) => Path.Combine(folder, "skins", "custom");
    public static string ManifestPath(string folder) => Path.Combine(Dir(folder), "skin.json");
    public static string FilePath(string folder, string action) => Path.Combine(Dir(folder), action + ".png");

    public static SkinManifest? Load(string folder)
    {
        try
        {
            string file = ManifestPath(folder);
            if (!File.Exists(file)) return null;
            var saved = JsonSerializer.Deserialize<SkinManifest>(File.ReadAllText(file));
            if (saved == null) return null;
            var clean = new SkinManifest { Name = string.IsNullOrWhiteSpace(saved.Name) ? "我的样式" : saved.Name.Trim() };
            foreach (var (id, _) in Actions)
                if (saved.Actions != null && saved.Actions.TryGetValue(id, out var a) && File.Exists(FilePath(folder, id)))
                    clean.Actions[id] = new SkinAction { File = id + ".png", Frames = Math.Clamp(a.Frames, 1, 64), Fps = Math.Clamp(a.Fps, 0, 60) };
            return clean.Actions.Count > 0 ? clean : null;
        }
        catch { return null; }
    }

    public static void Save(string folder, SkinManifest manifest)
    {
        Directory.CreateDirectory(Dir(folder));
        File.WriteAllText(ManifestPath(folder), JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }));
    }

    // Client shape: URLs served through the skins.catcursor.invalid virtual host.
    public static object ToClient(string folder, SkinManifest manifest)
    {
        var actions = new Dictionary<string, object>();
        foreach (var (id, _) in Actions)
        {
            if (!manifest.Actions.TryGetValue(id, out var a)) continue;
            string path = FilePath(folder, id);
            if (!File.Exists(path)) continue;
            actions[id] = new
            {
                url = "https://skins.catcursor.invalid/custom/" + id + ".png?v=" + File.GetLastWriteTimeUtc(path).Ticks,
                frames = a.Frames,
                fps = a.Fps
            };
        }
        return new { name = manifest.Name, actions };
    }
}

internal sealed class SkinSettings : Window
{
    sealed class Row
    {
        public string Id = "", Label = "";
        public string? Source;
        public TextBox Frames = null!, Fps = null!;
        public TextBlock Status = null!;
        public Button Pick = null!, Clear = null!;
    }

    readonly string folder;
    readonly List<Row> rows = new();
    readonly TextBox nameBox = new() { Margin = new Thickness(0, 6, 0, 12), Padding = new Thickness(6, 4, 6, 4), MaxLength = 24 };
    readonly Image preview = new() { Stretch = Stretch.Uniform };
    readonly TextBlock previewLabel = new() { Text = "预览", HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0), Foreground = Brush("#6B7280") };
    readonly DispatcherTimer timer = new();
    readonly List<BitmapSource> previewFrames = new();
    int previewIndex;

    public SkinManifest? Result { get; private set; }

    static Brush Brush(string hex) => (Brush)new BrushConverter().ConvertFromString(hex)!;

    public SkinSettings(string folder, SkinManifest? existing)
    {
        this.folder = folder;
        Title = "自定义样式 — MousePet";
        Width = 900;
        Height = 560;
        MinWidth = 860;
        MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Brushes.White;
        FontFamily = new FontFamily("Microsoft YaHei UI");
        FontSize = 13;
        Topmost = true;

        var root = new Grid { Margin = new Thickness(22) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
        header.Children.Add(new TextBlock { Text = "自定义样式", FontSize = 20, FontWeight = FontWeights.Bold, Foreground = Brush("#111827") });
        header.Children.Add(new TextBlock
        {
            Text = "给每个动作绑定一张横向多帧 PNG，小猫就会换成你的角色。未绑定的动作会自动借用相近动作的图片。",
            Foreground = Brush("#6B7280"), Margin = new Thickness(0, 5, 0, 0), TextWrapping = TextWrapping.Wrap
        });
        root.Children.Add(header);

        var content = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(280) });

        var list = new StackPanel();
        foreach (var (id, label) in SkinStore.Actions)
            list.Children.Add(BuildRow(id, label));
        list.Children.Add(new TextBlock
        {
            Text = "回退规则：奔跑→走动→待机，走动→奔跑→待机，拍击→推→奔跑→走动→待机，推→拍击→走动→奔跑→待机，睡觉→待机，待机→已绑定的其他动作。至少绑定一个动作即可保存。",
            TextWrapping = TextWrapping.Wrap, Foreground = Brush("#6B7280"), FontSize = 12, LineHeight = 18, Margin = new Thickness(0, 14, 16, 0)
        });
        content.Children.Add(list);

        var right = new StackPanel { Margin = new Thickness(18, 0, 0, 0) };
        right.Children.Add(new TextBlock { Text = "样式名称", FontWeight = FontWeights.SemiBold, Foreground = Brush("#111827") });
        right.Children.Add(nameBox);
        right.Children.Add(new Border { Height = 240, Background = Brush("#F3F4F6"), CornerRadius = new CornerRadius(8), Child = preview });
        right.Children.Add(previewLabel);
        right.Children.Add(new TextBlock
        {
            Text = "整张图等分为 N 帧，按帧率循环播放。透明背景的 PNG 效果最好；图片默认朝右，移动时会自动翻转。",
            TextWrapping = TextWrapping.Wrap, Foreground = Brush("#6B7280"), FontSize = 12, LineHeight = 18, Margin = new Thickness(0, 10, 0, 0)
        });
        Grid.SetColumn(right, 1);
        content.Children.Add(right);
        Grid.SetRow(content, 1);
        root.Children.Add(content);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = "取消", IsCancel = true, Padding = new Thickness(16, 5, 16, 5), Margin = new Thickness(0, 0, 8, 0) };
        cancel.Click += (_, _) => Close();
        var save = new Button
        {
            Content = "保存并应用", IsDefault = true, Padding = new Thickness(18, 5, 18, 5),
            Background = Brush("#2563EB"), Foreground = Brushes.White, BorderThickness = new Thickness(0)
        };
        save.Click += (_, _) => Save();
        buttons.Children.Add(cancel);
        buttons.Children.Add(save);
        Grid.SetRow(buttons, 2);
        root.Children.Add(buttons);
        Content = root;

        timer.Tick += (_, _) =>
        {
            if (previewFrames.Count < 2) { timer.Stop(); return; }
            previewIndex = (previewIndex + 1) % previewFrames.Count;
            preview.Source = previewFrames[previewIndex];
        };
        LoadExisting(existing);
    }

    Border BuildRow(string id, string label)
    {
        var row = new Row { Id = id, Label = label };
        var line = new StackPanel { Orientation = Orientation.Horizontal };
        line.Children.Add(new TextBlock
        {
            Text = label + "  " + id, Width = 96, VerticalAlignment = VerticalAlignment.Center,
            FontWeight = FontWeights.SemiBold, Foreground = Brush("#111827")
        });
        row.Pick = new Button { Content = "选择 PNG…", Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(0, 0, 6, 0) };
        row.Pick.Click += (_, _) => Pick(row);
        line.Children.Add(row.Pick);
        row.Clear = new Button { Content = "清除", Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(0, 0, 8, 0), IsEnabled = false };
        row.Clear.Click += (_, _) => Clear(row);
        line.Children.Add(row.Clear);
        row.Status = new TextBlock
        {
            Text = "未绑定（自动回退）", Width = 190, VerticalAlignment = VerticalAlignment.Center,
            Foreground = Brush("#6B7280"), TextTrimming = TextTrimming.CharacterEllipsis
        };
        line.Children.Add(row.Status);
        line.Children.Add(new TextBlock { Text = "帧数", VerticalAlignment = VerticalAlignment.Center, Foreground = Brush("#374151"), Margin = new Thickness(4, 0, 4, 0) });
        row.Frames = new TextBox { Text = "1", Width = 34, TextAlignment = TextAlignment.Center, Padding = new Thickness(0, 2, 0, 2), VerticalContentAlignment = VerticalAlignment.Center };
        line.Children.Add(row.Frames);
        line.Children.Add(new TextBlock { Text = "帧率", VerticalAlignment = VerticalAlignment.Center, Foreground = Brush("#374151"), Margin = new Thickness(8, 0, 4, 0) });
        row.Fps = new TextBox { Text = "8", Width = 42, TextAlignment = TextAlignment.Center, Padding = new Thickness(0, 2, 0, 2), VerticalContentAlignment = VerticalAlignment.Center };
        line.Children.Add(row.Fps);
        rows.Add(row);
        return new Border { Child = line, BorderBrush = Brush("#E5E7EB"), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(0, 9, 0, 9) };
    }

    void LoadExisting(SkinManifest? existing)
    {
        if (existing == null)
        {
            nameBox.Text = "我的样式";
            return;
        }
        nameBox.Text = existing.Name;
        foreach (var row in rows)
        {
            if (!existing.Actions.TryGetValue(row.Id, out var action)) continue;
            row.Source = SkinStore.FilePath(folder, row.Id);
            row.Clear.IsEnabled = true;
            row.Frames.Text = action.Frames.ToString();
            row.Fps.Text = action.Fps.ToString(CultureInfo.InvariantCulture);
            if (TrySize(row.Source, out int w, out int h)) UpdateStatus(row, w, h);
        }
        var first = rows.FirstOrDefault(r => r.Source != null);
        if (first != null) ShowPreview(first);
    }

    static bool TrySize(string path, out int width, out int height)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            width = decoder.Frames[0].PixelWidth;
            height = decoder.Frames[0].PixelHeight;
            return width > 0 && height > 0;
        }
        catch { width = height = 0; return false; }
    }

    void Pick(Row row)
    {
        var dialog = new OpenFileDialog { Filter = "PNG 图片|*.png", Title = row.Label + "：选择横向多帧 PNG", CheckFileExists = true };
        if (dialog.ShowDialog(this) != true) return;
        if (!TrySize(dialog.FileName, out int w, out int h))
        {
            Warn("无法读取这张 PNG 图片，请换一张试试。");
            return;
        }
        row.Source = dialog.FileName;
        row.Clear.IsEnabled = true;
        UpdateStatus(row, w, h);
        ShowPreview(row);
    }

    void Clear(Row row)
    {
        row.Source = null;
        row.Clear.IsEnabled = false;
        row.Status.Text = "未绑定（自动回退）";
        row.Status.Foreground = Brush("#6B7280");
        StopPreview("预览：未绑定");
    }

    void UpdateStatus(Row row, int w, int h)
    {
        row.Status.Text = "已选择：" + Path.GetFileName(row.Source) + "（" + w + "×" + h + "）";
        row.Status.Foreground = Brush("#374151");
        row.Status.ToolTip = row.Source;
    }

    void ShowPreview(Row row)
    {
        StopPreview("预览：" + row.Label);
        if (row.Source == null) return;
        int frames = int.TryParse(row.Frames.Text.Trim(), out int f) ? Math.Clamp(f, 1, 64) : 1;
        double fps = double.TryParse(row.Fps.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double r) ? Math.Clamp(r, 0, 60) : 0;
        try
        {
            var img = new BitmapImage();
            img.BeginInit();
            img.CacheOption = BitmapCacheOption.OnLoad;
            img.UriSource = new Uri(row.Source);
            img.EndInit();
            img.Freeze();
            if (frames > 1 && img.PixelWidth % frames == 0)
            {
                int width = img.PixelWidth / frames;
                for (int i = 0; i < frames; i++)
                {
                    var crop = new CroppedBitmap(img, new Int32Rect(i * width, 0, width, img.PixelHeight));
                    crop.Freeze();
                    previewFrames.Add(crop);
                }
            }
            else previewFrames.Add(img);
            previewIndex = 0;
            preview.Source = previewFrames[0];
            if (previewFrames.Count > 1 && fps > 0)
            {
                timer.Interval = TimeSpan.FromSeconds(1 / fps);
                timer.Start();
            }
        }
        catch { preview.Source = null; }
    }

    void StopPreview(string label)
    {
        timer.Stop();
        previewFrames.Clear();
        preview.Source = null;
        previewLabel.Text = label;
    }

    void Warn(string message) => MessageBox.Show(this, message, "自定义样式", MessageBoxButton.OK, MessageBoxImage.Warning);

    void Save()
    {
        string name = nameBox.Text.Trim();
        if (name.Length == 0) name = "我的样式";
        var manifest = new SkinManifest { Name = name };
        var bound = new List<Row>();
        foreach (var row in rows)
        {
            if (row.Source == null) continue;
            if (!int.TryParse(row.Frames.Text.Trim(), out int frames) || frames < 1 || frames > 64)
            {
                Warn(row.Label + "：帧数需为 1–64 的整数。");
                return;
            }
            if (!double.TryParse(row.Fps.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double fps) || fps < 0 || fps > 60)
            {
                Warn(row.Label + "：帧率需为 0–60 的数字。");
                return;
            }
            if (frames > 1 && fps <= 0)
            {
                Warn(row.Label + "：多帧动画的帧率需要大于 0。");
                return;
            }
            if (!TrySize(row.Source, out int w, out _))
            {
                Warn(row.Label + "：无法读取所选 PNG 图片。");
                return;
            }
            if (w % frames != 0)
            {
                Warn(row.Label + "：图片宽 " + w + "px 不能被帧数 " + frames + " 整除。");
                return;
            }
            manifest.Actions[row.Id] = new SkinAction { File = row.Id + ".png", Frames = frames, Fps = fps };
            bound.Add(row);
        }
        if (bound.Count == 0)
        {
            Warn("请至少为一个动作选择 PNG 图片。");
            return;
        }
        try
        {
            Directory.CreateDirectory(SkinStore.Dir(folder));
            foreach (var row in rows)
            {
                if (row.Source != null) continue;
                string stale = SkinStore.FilePath(folder, row.Id);
                if (File.Exists(stale)) File.Delete(stale);
            }
            foreach (var row in bound)
            {
                string target = SkinStore.FilePath(folder, row.Id);
                if (!string.Equals(Path.GetFullPath(row.Source!), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
                    File.Copy(row.Source!, target, true);
            }
            SkinStore.Save(folder, manifest);
        }
        catch (Exception ex)
        {
            Warn("保存样式失败：" + ex.Message);
            return;
        }
        Result = manifest;
        DialogResult = true;
    }
}
