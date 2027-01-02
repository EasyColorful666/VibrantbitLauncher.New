using SkiaSharp;
using Vibrant.UI;

namespace VibrantbitLauncher;

/// <summary>下载中心「主页」上的一张资源卡片的数据（来自 Modrinth 搜索 / 精选）。</summary>
public sealed class DiscoverItem
{
    public string ProjectId { get; init; } = string.Empty;
    public string ProjectType { get; init; } = ModrinthSearchService.TypeMod;
    public string Source { get; init; } = "Modrinth";
    public string Title { get; init; } = string.Empty;
    public string Author { get; init; } = string.Empty;
    public long Downloads { get; init; }
    public string CoverUrl { get; init; } = string.Empty;
    public string IconUrl { get; init; } = string.Empty;

    public string DownloadsText => FormatCount(Downloads);

    public static string FormatCount(long value)
    {
        if (value >= 100_000_000)
            return (value / 100_000_000d).ToString("0.##") + " 亿";
        if (value >= 10_000)
            return (value / 10_000d).ToString("0.#") + " 万";
        return value.ToString();
    }

    public static DiscoverItem FromHit(ModrinthSearchService.Hit hit, string fallbackType) => new()
    {
        ProjectId = hit.ProjectId,
        ProjectType = string.IsNullOrWhiteSpace(hit.ProjectType) ? fallbackType : hit.ProjectType,
        Title = hit.Title,
        Author = hit.Author,
        Downloads = hit.Downloads,
        CoverUrl = hit.CoverUrl,
        IconUrl = hit.IconUrl ?? string.Empty,
    };
}

/// <summary>卡片封面的占位色：项目没有图（或图还在路上）时按项目 ID 取一个稳定的底色。</summary>
internal static class DiscoverPalette
{
    private static readonly Color[] Colors =
    {
        Color.FromRgb(0x4C, 0x6E, 0xF5),
        Color.FromRgb(0x2E, 0xA0, 0x6B),
        Color.FromRgb(0xE0, 0x7A, 0x3F),
        Color.FromRgb(0x8A, 0x5C, 0xF0),
        Color.FromRgb(0x2B, 0x9C, 0xB8),
        Color.FromRgb(0xD1, 0x8C, 0x2A),
        Color.FromRgb(0xD4, 0x5A, 0x6E),
    };

    public static Color For(string? key)
    {
        unchecked
        {
            var hash = 17;
            foreach (var ch in key ?? string.Empty)
                hash = hash * 31 + ch;
            return Colors[(hash & 0x7fffffff) % Colors.Length];
        }
    }
}

/// <summary>
/// 封面图的内存缓存与异步加载。
///
/// <para>
/// 磁盘缓存交给 <see cref="Helpers.RemoteImageCache"/>（按 URL 落文件）。解码时按展示尺寸
/// 降采样：Modrinth 画廊原图动辄 1920×1057，整图解码一张就是 7.7MB 原生内存，
/// 十几张卡片能吃掉几十 MB。卡片 / 缩略图 / 图标 / 横幅各留一档宽度（见 <see cref="MaxWidth"/>）。
/// </para>
///
/// <para>
/// 内存里按解码后的字节数做 LRU（上限 <see cref="BudgetBytes"/>）。同一张图被多张卡片
/// 同时请求时只下载一次，下载完统一回调。被淘汰的图只丢引用、不 Dispose ——
/// 控件手里可能还握着它，等没人引用后由 <see cref="Helpers.MemoryTrim"/> 的强制回收连原生内存一起还掉。
/// </para>
/// </summary>
internal static class CoverImages
{
    /// <summary>这张图要画多大：决定解码时的降采样档位，也参与缓存键。</summary>
    internal enum Kind
    {
        Icon,
        Card,
        Banner,
        Thumb
    }

    private sealed class Entry
    {
        public Entry(string key, SKImage? image)
        {
            Key = key;
            Image = image;
            Bytes = image is null ? 0L : (long)image.Width * image.Height * 4;
        }

        public string Key { get; }
        public SKImage? Image { get; }
        public long Bytes { get; }
    }

    /// <summary>解码后像素总占用上限。超过就淘汰最久没被碰过的那张。</summary>
    private const long BudgetBytes = 10L * 1024 * 1024;

    private static readonly object Sync = new();
    private static readonly Dictionary<string, LinkedListNode<Entry>> Cache = new(StringComparer.Ordinal);
    private static readonly LinkedList<Entry> Lru = new();
    private static readonly Dictionary<string, List<Action>> Waiting = new(StringComparer.Ordinal);
    private static long _bytes;

    private static string MakeKey(string url, Kind kind) => (char)('0' + (int)kind) + "|" + url;

    private static int MaxWidth(Kind kind) => kind switch
    {
        Kind.Icon => 144,
        Kind.Card => 440,
        Kind.Banner => 1200,
        _ => 400
    };

    public static SKImage? Peek(string? url, Kind kind = Kind.Card)
    {
        if (string.IsNullOrWhiteSpace(url))
            return null;

        lock (Sync)
        {
            if (!Cache.TryGetValue(MakeKey(url, kind), out var node))
                return null;

            Lru.Remove(node);
            Lru.AddLast(node);
            return node.Value.Image;
        }
    }

    public static void Request(string? url, Kind kind, Action onReady)
    {
        if (string.IsNullOrWhiteSpace(url))
            return;

        var key = MakeKey(url, kind);
        lock (Sync)
        {
            if (Cache.ContainsKey(key))
                return;

            if (Waiting.TryGetValue(key, out var list))
            {
                list.Add(onReady);
                return;
            }

            Waiting[key] = new List<Action> { onReady };
        }

        _ = LoadAsync(key, url!, kind);
    }

    /// <summary>
    /// 闲置回收时清空缓存：还挂在控件上的图不受影响；已经离开页面的图就此失去最后一个引用，
    /// 紧随其后的强制 GC 会把对应的原生像素内存一起收走。
    /// </summary>
    public static void Clear()
    {
        lock (Sync)
        {
            Cache.Clear();
            Lru.Clear();
            _bytes = 0;
        }
    }

    private static async Task LoadAsync(string key, string url, Kind kind)
    {
        SKImage? image = null;
        try
        {
            // 不切 ConfigureAwait：真实运行时靠 UI 同步上下文回到 UI 线程；
            // 无头截图没有消息循环，续体落在线程池上也直接改（探针此刻没在渲染）。
            var path = await Helpers.RemoteImageCache.LoadAsync(url);
            if (!string.IsNullOrEmpty(path))
                image = DecodeScaled(path, MaxWidth(kind));
        }
        catch (Exception)
        {
            image = null;
        }

        List<Action>? callbacks;
        lock (Sync)
        {
            Waiting.Remove(key, out callbacks);
            AddLocked(key, image);
        }

        if (callbacks is null)
            return;

        foreach (var callback in callbacks)
        {
            try
            {
                callback();
            }
            catch (Exception)
            {
                // 单张图失败不该影响别的卡片
            }
        }
    }

    private static void AddLocked(string key, SKImage? image)
    {
        if (Cache.TryGetValue(key, out var existing))
        {
            Lru.Remove(existing);
            Lru.AddLast(existing);
            return;
        }

        var entry = new Entry(key, image);
        Cache[key] = Lru.AddLast(entry);
        _bytes += entry.Bytes;

        while (_bytes > BudgetBytes && Lru.First is { } oldest)
        {
            Lru.RemoveFirst();
            Cache.Remove(oldest.Value.Key);
            _bytes -= oldest.Value.Bytes;
        }
    }

    /// <summary>
    /// 按目标宽度降采样解码。先请编解码器直接按比例解（JPEG / PNG / WebP 都支持），
    /// 解不了（少见的格式）再退回整图解码后画进缩小后的表面。
    /// </summary>
    private static SKImage? DecodeScaled(string path, int maxWidth)
    {
        try
        {
            using var codec = SKCodec.Create(path);
            if (codec is not null)
            {
                var info = codec.Info;
                if (info.Width > maxWidth && info.Width > 0 && info.Height > 0)
                {
                    var scaled = codec.GetScaledDimensions(maxWidth / (float)info.Width);
                    var w = Math.Max(1, scaled.Width);
                    var h = Math.Max(1, scaled.Height);
                    if (w <= maxWidth + 2)
                    {
                        var target = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
                        using var scaledBitmap = new SKBitmap(target);
                        var decoded = codec.GetPixels(target, scaledBitmap.GetPixels());
                        if (decoded is SKCodecResult.Success or SKCodecResult.IncompleteInput)
                            return SKImage.FromBitmap(scaledBitmap);
                    }
                }
                else
                {
                    var target = new SKImageInfo(info.Width, info.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
                    using var bitmap = new SKBitmap(target);
                    var decoded = codec.GetPixels(target, bitmap.GetPixels());
                    if (decoded is SKCodecResult.Success or SKCodecResult.IncompleteInput)
                        return SKImage.FromBitmap(bitmap);
                }
            }
        }
        catch (Exception)
        {
            // 落到下面的整图兜底
        }

        try
        {
            using var full = SKBitmap.Decode(path);
            if (full is null)
                return null;

            if (full.Width <= maxWidth || full.Width <= 0 || full.Height <= 0)
                return SKImage.FromBitmap(full);

            var w = maxWidth;
            var h = Math.Max(1, (int)Math.Round(full.Height * (maxWidth / (double)full.Width)));
            using var surface = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
            surface.Canvas.Clear(SKColors.Transparent);
            using var fullImage = SKImage.FromBitmap(full);
            surface.Canvas.DrawImage(fullImage, new SKRect(0, 0, w, h), new SKSamplingOptions(SKFilterMode.Linear), null);
            using var pixmap = surface.PeekPixels();
            return pixmap is null ? null : SKImage.FromPixelCopy(pixmap);
        }
        catch (Exception)
        {
            return null;
        }
    }
}

/// <summary>发现页卡片（扇形卡 + 网格卡共用）的绘制：封面、底部渐暗、来源徽标、标题与下载量。</summary>
internal static class CardArt
{
    private static readonly TextLayout Badge = TextLayout.Build("Modrinth", 10.5, true, 0, TextWrap.NoWrap);
    private static readonly Color White = Color.FromRgb(255, 255, 255);
    private static readonly Color WhiteSoft = Color.FromArgb(214, 255, 255, 255);
    private static readonly Color ModrinthGreen = Color.FromRgb(27, 217, 106);

    public static void Draw(
        RenderContext ctx,
        Rect rect,
        SKImage? cover,
        TextLayout title,
        TextLayout meta,
        Color placeholder,
        double radius,
        double active)
    {
        var theme = Theme.Current;

        ctx.FillRoundRect(rect, radius, placeholder);

        if (cover is not null)
        {
            ctx.PushClipRound(rect, radius);
            ctx.DrawImageUniform(cover, rect, crop: true);
            ctx.Pop();
        }
        else
        {
            var size = Math.Min(rect.Width, rect.Height) * 0.26;
            var box = new Rect(
                rect.X + (rect.Width - size) / 2,
                rect.Y + (rect.Height - size) / 2 - 8,
                size,
                size);
            Icon.DrawStatic(ctx, IconPaths.Box, box, White.Fade(0.34), 1.4);
        }

        // 底部渐暗：保证白色标题在任何封面上都读得清
        ctx.PushClipRound(rect, radius);
        DrawScrim(ctx, rect);
        ctx.Pop();

        // 左上角来源徽标
        var badgeW = 30 + Badge.Width;
        var pill = new Rect(rect.X + 10, rect.Y + 10, badgeW, 22);
        ctx.FillRoundRect(pill, 11, Color.FromArgb(150, 0, 0, 0));
        ctx.FillCircle(new Point(pill.X + 13, pill.Y + 11), 3.5, ModrinthGreen);
        Badge.Draw(ctx, pill.X + 21, Math.Round(pill.Y + (22 - Badge.Height) / 2), White);

        // 底部：标题 + 下载量
        const double pad = 12;
        var metaY = rect.Bottom - 11 - meta.Height;
        var titleY = metaY - 2 - title.Height;
        title.Draw(ctx, rect.X + pad, titleY, White);

        var iconY = metaY + (meta.Height - 13) / 2;
        Icon.DrawStatic(ctx, IconPaths.Download, new Rect(rect.X + pad, iconY, 13, 13), WhiteSoft, 1.9);
        meta.Draw(ctx, rect.X + pad + 13 + 5, metaY, WhiteSoft);

        if (active > 0.02)
            ctx.StrokeRoundRect(rect.Deflate(1), Math.Max(0, radius - 1), theme.Accent.Fade(active * 0.95), 2);
    }

    private static void DrawScrim(RenderContext ctx, Rect rect)
    {
        var top = (float)(rect.Y + rect.Height * 0.36);
        var bottom = (float)rect.Bottom;
        if (bottom <= top)
            return;

        using var paint = new SKPaint { IsAntialias = true };
        using var shader = SKShader.CreateLinearGradient(
            new SKPoint(0, top),
            new SKPoint(0, bottom),
            new[] { new SKColor(0, 0, 0, 0), new SKColor(0, 0, 0, 205) },
            null,
            SKShaderTileMode.Clamp);
        paint.Shader = shader;
        ctx.Canvas.DrawRect(
            new SKRect((float)rect.X, (float)rect.Y, (float)rect.Right, (float)rect.Bottom),
            paint);
    }
}

/// <summary>
/// 发现页顶部的扇形封面卡列。
///
/// <para>
/// 整排卡片由一个元素自绘：每张卡有自己的倾斜角与弧线高度，封面图、徽标、标题直接画在
/// 一条条「位置 → 角度 → 缩放」的变换里。这样做的原因是悬停时卡片的「摆正 + 放大 +
/// 邻居受影响」必须逐帧连续变化，交给独立子元素去排版会互相挤压，做不到"不挤邻居"。
/// </para>
///
/// <para>
/// <b>动效只播一次、且一定会收敛：</b>入场在数据到达后开始（逐张淡入 + 轻微上浮），
/// 由 <see cref="_clock"/> 单向前进，播完置 <see cref="_entranceDone"/>，之后不再重播；
/// 悬停用指数逼近，所有状态收敛后 <see cref="Tick"/> 返回 false，不再申请下一帧。
/// </para>
/// </summary>
public sealed class FanDeck : Element
{
    private const double CardWidth = 180;
    private const double CardHeight = 236;
    private const double CardRadius = 16;
    private const double InDuration = 0.42;
    private const double Stagger = 0.065;
    private const double RestTiltDeg = 3.0; // 每远离中心一张，多倾斜 3°

    private readonly List<DiscoverItem> _items = new();
    private readonly List<SKImage?> _covers = new();
    private readonly List<TextLayout> _titles = new();
    private readonly List<TextLayout> _metas = new();

    private double[] _self = Array.Empty<double>();
    private double[] _near = Array.Empty<double>();

    private double _clock;
    private bool _entranceDone = true;

    private int _hoverIndex = -1;
    private int _pressedIndex = -1;

    /// <summary>点了某张卡（去概览页）。</summary>
    public event Action<DiscoverItem>? Activated;

    public int ItemCount => _items.Count;

    public FanDeck()
    {
        // 扇形里的卡会旋转、悬停会放大：留足上下余量，否则底边会被元素边界裁成一条平口
        Height = CardHeight + 80;
        IsInteractive = true;
        Cursor = CursorKind.Hand;
    }

    public void SetItems(IReadOnlyList<DiscoverItem> items)
    {
        _items.Clear();
        _covers.Clear();
        _titles.Clear();
        _metas.Clear();

        foreach (var item in items)
        {
            _items.Add(item);
            _titles.Add(TextLayout.Build(item.Title, 15, true, CardWidth - 24, TextWrap.NoWrap, 1, true));
            _metas.Add(TextLayout.Build(item.DownloadsText, 11.5, false, 0, TextWrap.NoWrap));

            var url = item.CoverUrl;
            _covers.Add(CoverImages.Peek(url, CoverImages.Kind.Card));
            var index = _items.Count - 1;
            if (!string.IsNullOrWhiteSpace(url))
            {
                CoverImages.Request(url, CoverImages.Kind.Card, () =>
                {
                    if (index < _items.Count && string.Equals(_items[index].CoverUrl, url, StringComparison.Ordinal))
                    {
                        _covers[index] = CoverImages.Peek(url, CoverImages.Kind.Card);
                        InvalidateRender();
                    }
                });
            }
        }

        _self = new double[_items.Count];
        _near = new double[_items.Count];
        _hoverIndex = -1;
        _pressedIndex = -1;
        _clock = 0;
        _entranceDone = _items.Count == 0 || Motion.Instant || !Motion.AnimationEnabled;

        InvalidateMeasure();
        InvalidateRender();
        if (!_entranceDone)
            RequestFrame();
    }

    protected override Size MeasureCore(Size available)
    {
        var width = double.IsInfinity(available.Width) ? 760 : available.Width;
        return new Size(width, Height);
    }

    public override bool Tick(double dt)
    {
        if (_items.Count == 0)
            return false;

        var alive = false;

        if (!_entranceDone)
        {
            _clock += Math.Min(dt, 0.05) * Motion.SpeedFactor;
            var total = (_items.Count - 1) * Stagger + InDuration;
            if (_clock >= total)
                _entranceDone = true;

            alive = true;
        }

        for (var k = 0; k < _items.Count; k++)
        {
            var selfTarget = k == _hoverIndex ? 1.0 : 0.0;
            var nearTarget = _hoverIndex < 0
                ? 0.0
                : Math.Max(0.0, 1.0 - Math.Abs(k - _hoverIndex) / 3.0);

            if (Anim.Approach(ref _self[k], selfTarget, dt, 17))
                alive = true;
            if (Anim.Approach(ref _near[k], nearTarget, dt, 12))
                alive = true;
        }

        if (alive)
            InvalidateRender();

        return alive;
    }

    private double Appear(int index)
    {
        if (_entranceDone)
            return 1;

        var p = Math.Clamp((_clock - index * Stagger) / InDuration, 0, 1);
        return 1 - Math.Pow(1 - p, 3);
    }

    private (double Cx, double Cy, double AngleRad, double Scale) Pose(int index)
    {
        var n = _items.Count;
        var width = Math.Max(1, Bounds.Width);
        var step = n > 1
            ? Math.Min(CardWidth * 0.60, Math.Max(36, (width - CardWidth - 16) / (n - 1)))
            : 0;
        var total = step * (n - 1) + CardWidth;
        var left = (width - total) / 2;
        var mid = (n - 1) / 2.0;

        var self = _self[index];
        var near = _near[index];
        var dir = _hoverIndex < 0 ? 0 : Math.Sign(index - _hoverIndex);

        var baseCx = left + CardWidth / 2 + index * step;
        var baseCy = Bounds.Height / 2 + (index - mid) * (index - mid) * 3.0 - 2;
        var restTilt = (index - mid) * RestTiltDeg;

        // 悬停的卡：摆正（角度→0）、放大、略上浮；
        // 相邻的卡：被轻微推开（沿各自方向移一点、再多歪一点、略缩小），距离越远越弱。
        var cx = baseCx + dir * near * 15 * (1 - self);
        var cy = baseCy - self * 10 + near * (1 - self) * 4;
        var tilt = restTilt * (1 - self) + dir * near * (1 - self) * 2.2;
        var scale = 1 + 0.075 * self - 0.03 * near * (1 - self);

        return (cx, cy, tilt * Math.PI / 180.0, scale);
    }

    protected override void RenderCore(RenderContext ctx)
    {
        var n = _items.Count;
        if (n == 0)
            return;

        // 非悬停的先画（高索引在上），悬停的最后画 → 它永远压在最上层
        for (var pass = 0; pass < 2; pass++)
        {
            for (var k = 0; k < n; k++)
            {
                var hovered = k == _hoverIndex;
                if ((pass == 1) != hovered)
                    continue;

                DrawOne(ctx, k);
            }
        }
    }

    private void DrawOne(RenderContext ctx, int k)
    {
        var appear = Appear(k);
        if (appear <= 0.001)
            return;

        var pose = Pose(k);
        var rise = Motion.MovementEnabled ? (1 - appear) * 26 : 0;
        var scale = pose.Scale * (0.94 + 0.06 * appear);

        var canvas = ctx.Canvas;
        var saved = canvas.Save();
        canvas.Translate((float)pose.Cx, (float)(pose.Cy + rise));
        canvas.RotateDegrees((float)(pose.AngleRad * 180.0 / Math.PI));
        canvas.Scale((float)scale);
        canvas.Translate((float)(-CardWidth / 2), (float)(-CardHeight / 2));

        var layered = appear < 0.999;
        if (layered)
            ctx.PushOpacity(appear);

        var rect = new Rect(0, 0, CardWidth, CardHeight);
        var active = _self[k];
        if (active > 0.03)
            ctx.DrawSoftShadow(rect.Offset(0, 7), CardRadius, 11 * active, Theme.Current.Shadow.Fade(0.30 * active));

        var item = _items[k];
        CardArt.Draw(ctx, rect, _covers[k], _titles[k], _metas[k], DiscoverPalette.For(item.ProjectId), CardRadius, active);

        if (layered)
            ctx.Pop();

        canvas.RestoreToCount(saved);
    }

    // ===== 命中与交互 =====

    private int HitCard(Point p)
    {
        var n = _items.Count;
        if (n == 0)
            return -1;

        if (_hoverIndex >= 0 && _hoverIndex < n && Contains(_hoverIndex, p))
            return _hoverIndex;

        for (var k = n - 1; k >= 0; k--)
        {
            if (k == _hoverIndex)
                continue;
            if (Contains(k, p))
                return k;
        }

        return -1;
    }

    private bool Contains(int index, Point p)
    {
        var pose = Pose(index);
        var dx = p.X - pose.Cx;
        var dy = p.Y - pose.Cy;
        var cos = Math.Cos(-pose.AngleRad);
        var sin = Math.Sin(-pose.AngleRad);
        var lx = dx * cos - dy * sin;
        var ly = dx * sin + dy * cos;
        var hw = CardWidth * 0.5 * pose.Scale;
        var hh = CardHeight * 0.5 * pose.Scale;
        return Math.Abs(lx) <= hw && Math.Abs(ly) <= hh;
    }

    private void SetHover(int index)
    {
        if (_hoverIndex == index)
            return;

        _hoverIndex = index;
        RequestFrame();
        InvalidateRender();
    }

    protected override void OnPointerEntered(PointerEventArgs e) => SetHover(HitCard(e.Position));

    protected override void OnPointerMoved(PointerEventArgs e) => SetHover(HitCard(e.Position));

    protected override void OnPointerExited(PointerEventArgs e)
    {
        _pressedIndex = -1;
        SetHover(-1);
    }

    protected override void OnPointerPressed(PointerEventArgs e)
    {
        if (e.IsLeftButton)
            _pressedIndex = HitCard(e.Position);
    }

    protected override void OnPointerReleased(PointerEventArgs e)
    {
        if (!e.IsLeftButton)
            return;

        var hit = HitCard(e.Position);
        var pressed = _pressedIndex;
        _pressedIndex = -1;

        if (hit >= 0 && hit == pressed && hit < _items.Count)
            Activated?.Invoke(_items[hit]);
    }
}

/// <summary>发现页下方网格里的一张资源卡片（无倾斜，悬停轻微放大 + 上浮，入场淡入）。</summary>
public sealed class DiscoverCard : Element
{
    private const double CardRadius = 14;
    private const double InDuration = 0.32;

    private DiscoverItem? _item;
    private SKImage? _cover;
    private string _coverUrl = string.Empty;

    private TextLayout? _title;
    private TextLayout? _meta;
    private double _layoutWidth = -1;

    private bool _hovered;
    private double _hover;

    private double _clock;
    private double _delay;
    private bool _entranceDone = true;

    public event Action<DiscoverItem>? Activated;

    public DiscoverCard()
    {
        Height = 172;
        IsInteractive = true;
        Focusable = true;
        Cursor = CursorKind.Hand;
    }

    public DiscoverItem? Item => _item;

    public void SetItem(DiscoverItem item)
    {
        _item = item;
        _coverUrl = item.CoverUrl;
        _cover = CoverImages.Peek(_coverUrl, CoverImages.Kind.Card);
        _layoutWidth = -1;
        _title = null;
        _meta = null;

        if (!string.IsNullOrWhiteSpace(_coverUrl))
        {
            CoverImages.Request(_coverUrl, CoverImages.Kind.Card, () =>
            {
                if (_item is null || !string.Equals(_coverUrl, _item.CoverUrl, StringComparison.Ordinal))
                    return;

                _cover = CoverImages.Peek(_coverUrl, CoverImages.Kind.Card);
                InvalidateRender();
            });
        }

        InvalidateMeasure();
        InvalidateRender();
    }

    /// <summary>入场淡入（首帧延迟 <paramref name="delay"/> 秒）。只播一次。</summary>
    public void PlayEntrance(double delay)
    {
        if (Motion.Instant || !Motion.AnimationEnabled)
        {
            _entranceDone = true;
            return;
        }

        _entranceDone = false;
        _delay = Math.Max(0, delay);
        _clock = 0;
        RequestFrame();
    }

    private void EnsureLayouts(double width)
    {
        if (_item is null || width <= 0)
            return;

        var rounded = Math.Round(width, 1);
        if (Math.Abs(_layoutWidth - rounded) < 0.05 && _title is not null && _meta is not null)
            return;

        _layoutWidth = rounded;
        _title = TextLayout.Build(_item.Title, 14.5, true, Math.Max(24, rounded - 24), TextWrap.NoWrap, 1, true);
        _meta = TextLayout.Build(_item.DownloadsText, 11.5, false, 0, TextWrap.NoWrap);
    }

    protected override Size MeasureCore(Size available)
    {
        var width = double.IsInfinity(available.Width) ? 240 : available.Width;
        EnsureLayouts(width);
        return new Size(width, Height);
    }

    public override bool Tick(double dt)
    {
        var alive = false;

        if (Anim.Approach(ref _hover, _hovered ? 1 : 0, dt, 16))
            alive = true;

        // 用基类的渲染缩放 / 偏移做悬停放大上浮：不挤布局、不影响命中
        RenderScale = 1 + 0.03 * _hover;
        RenderOffset = new Point(0, -3 * _hover);

        if (!_entranceDone)
        {
            _clock += Math.Min(dt, 0.05) * Motion.SpeedFactor;
            if (_clock >= _delay + InDuration)
                _entranceDone = true;

            alive = true;
        }

        if (alive)
            InvalidateRender();

        return alive;
    }

    private double Appear()
    {
        if (_entranceDone)
            return 1;

        var p = Math.Clamp((_clock - _delay) / InDuration, 0, 1);
        return 1 - Math.Pow(1 - p, 3);
    }

    protected override void RenderCore(RenderContext ctx)
    {
        if (_item is null || _title is null || _meta is null)
            return;

        var appear = Appear();
        if (appear <= 0.001)
            return;

        EnsureLayouts(Bounds.Width);

        var layered = appear < 0.999;
        if (layered)
            ctx.PushOpacity(appear);

        var rise = Motion.MovementEnabled ? (1 - appear) * 16 : 0;
        if (rise > 0.01)
            ctx.Push(0, rise);

        var rect = new Rect(0, 0, Bounds.Width, Bounds.Height);
        if (_hover > 0.03)
            ctx.DrawSoftShadow(rect.Offset(0, 5), CardRadius, 9 * _hover, Theme.Current.Shadow.Fade(0.22 * _hover));

        CardArt.Draw(ctx, rect, _cover, _title, _meta, DiscoverPalette.For(_item.ProjectId), CardRadius, _hover);
        DrawFocusRing(ctx, CardRadius);

        if (rise > 0.01)
            ctx.Pop();

        if (layered)
            ctx.Pop();
    }

    protected override void OnPointerEntered(PointerEventArgs e)
    {
        _hovered = true;
        RequestFrame();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        _hovered = false;
        RequestFrame();
    }

    protected override void OnPointerReleased(PointerEventArgs e)
    {
        if (!e.IsLeftButton || _item is null)
            return;

        if (new Rect(0, 0, Bounds.Width, Bounds.Height).Contains(e.Position))
            Activated?.Invoke(_item);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if ((e.Key is Key.Enter or Key.Space) && _item is not null)
        {
            e.IsHandled = true;
            Activated?.Invoke(_item);
        }
    }
}

/// <summary>
/// 圆形图标按钮：压在资源横幅的封面图上（收藏 / 分享）。
/// 深色半透明底 + 白图标，任何封面上都看得清；悬停提亮、按下回缩，点击事件交给外面。
/// </summary>
public sealed class CircleIconButton : Element
{
    private double _hover;
    private bool _hovered;
    private double _press;
    private bool _pressed;
    private bool _active;

    public string IconData { get; set; } = string.Empty;
    public double Size { get; set; } = 40;
    public Color? Foreground { get; set; }

    public bool Active
    {
        get => _active;
        set
        {
            if (_active == value)
                return;

            _active = value;
            InvalidateRender();
        }
    }

    public event Action? Click;

    public CircleIconButton()
    {
        IsInteractive = true;
        Focusable = true;
        Cursor = CursorKind.Hand;
        Width = 40;
        Height = 40;
    }

    protected override Size MeasureCore(Size available) => new(Size, Size);

    public override bool Tick(double dt)
    {
        var alive = false;
        if (Anim.Approach(ref _hover, _hovered ? 1 : 0, dt, 18))
            alive = true;
        if (Anim.Approach(ref _press, _pressed ? 1 : 0, dt, 26))
            alive = true;

        if (alive)
            InvalidateRender();

        return alive;
    }

    protected override void OnPointerEntered(PointerEventArgs e)
    {
        _hovered = true;
        RequestFrame();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        _hovered = false;
        _pressed = false;
        RequestFrame();
    }

    protected override void OnPointerPressed(PointerEventArgs e)
    {
        if (e.IsLeftButton)
        {
            _pressed = true;
            RequestFrame();
        }
    }

    protected override void OnPointerReleased(PointerEventArgs e)
    {
        var wasPressed = _pressed;
        _pressed = false;
        RequestFrame();

        var d = Math.Min(Bounds.Width, Bounds.Height);
        var inside = new Rect((Bounds.Width - d) / 2, (Bounds.Height - d) / 2, d, d).Contains(e.Position);
        if (wasPressed && inside)
            Click?.Invoke();
    }

    protected override void RenderCore(RenderContext ctx)
    {
        var theme = Theme.Current;
        var d = Math.Min(Bounds.Width, Bounds.Height);
        if (d <= 0)
            return;

        var rect = new Rect((Bounds.Width - d) / 2, (Bounds.Height - d) / 2, d, d);

        if (Motion.AnimationEnabled && _press > 0.003)
        {
            var s = 1 - 0.06 * _press;
            ctx.Push(rect.X + d * (1 - s) / 2, rect.Y + d * (1 - s) / 2, s);
            DrawCore(ctx, rect, d, theme);
            ctx.Pop();
            return;
        }

        DrawCore(ctx, rect, d, theme);
    }

    private void DrawCore(RenderContext ctx, Rect rect, double d, Theme theme)
    {
        var bg = _active
            ? theme.Accent.Fade(0.95).Blend(theme.AccentHover, _hover * 0.6)
            : Color.FromArgb((byte)Math.Round(92 + 56 * _hover), 0, 0, 0);

        ctx.FillCircle(rect.Center, d / 2, bg);

        var icon = Math.Round(d * 0.46);
        Icon.DrawStatic(
            ctx,
            IconData,
            new Rect(rect.X + (d - icon) / 2, rect.Y + (d - icon) / 2, icon, icon),
            Foreground ?? Color.FromRgb(255, 255, 255),
            1.7);

        if (IsFocused)
            ctx.StrokeRoundRect(rect.Deflate(1), d / 2, theme.FocusRing, 2);
    }
}
