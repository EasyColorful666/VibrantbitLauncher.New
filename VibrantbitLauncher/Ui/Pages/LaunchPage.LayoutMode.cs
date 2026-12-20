using VibrantbitLauncher.Services;

namespace VibrantbitLauncher.Pages;

/// <summary>
/// 启动页的布局模式：不跳页，直接在整页盖一层遮层罩（<c>layoutLayer</c>）。
/// 罩里复用 <see cref="LayoutCanvas"/> / <see cref="LayoutCard"/> / <see cref="PaletteChip"/>：
/// 从底栏拖（或点）控件进画布，按住画布里的卡片拖动换位置，右上角 × 移除。
///
/// <para>
/// 罩里的改动只在内存里：右下角「保存」写回 <see cref="AppSettings.HomeLayout"/> 并立刻重建启动页卡片；
/// 「退出」直接丢掉本次改动。遮层罩下面的真实页面保留显示但关掉命中，所有指针事件都归罩里。
/// </para>
/// </summary>
public sealed partial class LaunchPage
{
    /// <summary>从设置页跳回启动页时，OnShown 里自动进布局模式。</summary>
    private static bool _enterLayoutOnNextShow;

    private Border _layoutLayer = null!;
    private ScrollViewer _layoutScroll = null!;
    private TextBlock _layoutEmptyHint = null!;
    private WrapPanel _layoutPaletteHost = null!;
    private readonly LayoutCanvas _layoutCanvas = new();
    private readonly List<PaletteChip> _layoutChips = new();

    private bool _layoutMode;

    /// <summary>正在从底栏拖出来、还没松手的卡片。</summary>
    private PaletteChip? _layoutDragChip;
    private LayoutCard? _layoutDragCard;

    /// <summary>从别的页面请求：下一次显示启动页时直接进布局模式。</summary>
    public static void RequestLayoutMode() => _enterLayoutOnNextShow = true;

    //  ==================== 初始化  ====================

    private void InitLayoutLayer()
    {
        _layoutLayer = Find<Border>("layoutLayer");
        _layoutScroll = Find<ScrollViewer>("layoutScroll");
        _layoutEmptyHint = Find<TextBlock>("layoutEmptyHint");
        _layoutPaletteHost = Find<WrapPanel>("layoutPaletteHost");
        _layoutScroll.Child = _layoutCanvas;

        // 遮层罩是内容网格的兄弟（铺满整页），内部补一圈页面边距，内容与页面原位置对齐
        _layoutLayer.Padding = Theme.Current.PagePadding;
        _layoutLayer.Background = Theme.Current.Scrim;

        foreach (var preset in HomeCardCatalog.All)
        {
            var chip = new PaletteChip(preset);
            chip.DragStarted += BeginPaletteDrag;
            chip.DragMoved += MovePaletteDrag;
            chip.DragEnded += EndPaletteDrag;
            chip.Clicked += OnLayoutChipClicked;
            _layoutChips.Add(chip);
            _layoutPaletteHost.Add(chip);
        }
    }

    //  ==================== 进入 / 退出  ====================

    private void OnCustomLayoutClick() => EnterLayoutMode();

    /// <summary>进入布局模式：盖遮层罩，下面的真实页面不再接指针。</summary>
    private void EnterLayoutMode()
    {
        if (_layoutMode)
            return;

        _layoutMode = true;

        foreach (var child in ((Panel)Root).Children)
        {
            if (!ReferenceEquals(child, _layoutLayer))
                child.HitTestMode = HitTestMode.None;
        }

        LoadLayoutEditor();
        _layoutLayer.IsVisible = true;
        _layoutLayer.InvalidateMeasure();
        UpdateLayoutChrome();
    }

    /// <summary>退出布局模式；<paramref name="save"/> 为 false 时丢弃罩里没保存的改动。</summary>
    private void ExitLayoutMode(bool save)
    {
        if (!_layoutMode)
            return;

        if (save)
            SaveLayoutFromEditor();

        _layoutMode = false;
        _layoutLayer.IsVisible = false;

        foreach (var child in ((Panel)Root).Children)
            child.HitTestMode = HitTestMode.Default;

        _layoutCanvas.ClearAll();
        _layoutDragChip = null;
        _layoutDragCard = null;

        if (!save)
            return;

        BuildCustomCards();
        RefreshDynamicCards();
        AppServices.Notifications?.Success("布局已保存", "自定义布局");
    }

    private void OnLayoutExitClick() => ExitLayoutMode(save: false);

    private void OnLayoutSaveClick() => ExitLayoutMode(save: true);

    //  ==================== 画布内容  ====================

    private void LoadLayoutEditor()
    {
        _layoutCanvas.ClearAll();
        _layoutDragChip = null;
        _layoutDragCard = null;

        // 旧版只记勾选顺序的 HomeCustomCards 会在这里首次迁成坐标
        foreach (var slot in SettingsService.EnsureHomeLayout().ToList())
        {
            if (HomeCardCatalog.Find(slot.Id) is not { } preset)
                continue;

            if (_layoutCanvas.Children.OfType<LayoutCard>().Any(c => c.CardId == preset.Id))
                continue;

            var card = CreateLayoutCard(preset, slot.X, slot.Y);
            _layoutCanvas.AddAt(card, slot.X, slot.Y);
        }
    }

    private LayoutCard CreateLayoutCard(HomeCardPreset preset, double ratioX, double y)
    {
        var card = new LayoutCard(preset, _layoutCanvas)
        {
            RatioX = LayoutCanvas.ClampRatio(ratioX),
            Y = LayoutCanvas.ClampY(y)
        };

        card.RemoveRequested += OnLayoutCardRemoveRequested;
        return card;
    }

    private void SaveLayoutFromEditor()
    {
        var slots = new List<HomeCardSlot>();
        foreach (var card in _layoutCanvas.Children.OfType<LayoutCard>())
        {
            slots.Add(new HomeCardSlot
            {
                Id = card.CardId,
                X = Math.Round(card.RatioX, 4),
                Y = Math.Round(card.Y)
            });
        }

        SettingsService.Current.HomeLayout = slots;
        SettingsService.Save();
    }

    private void UpdateLayoutChrome()
    {
        var placed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var card in _layoutCanvas.Children.OfType<LayoutCard>())
            placed.Add(card.CardId);

        foreach (var chip in _layoutChips)
            chip.InLayout = placed.Contains(chip.Preset.Id);

        _layoutEmptyHint.IsVisible = _layoutCanvas.ItemCount == 0;
    }

    //  ==================== 添加 / 移除  ====================

    private void OnLayoutCardRemoveRequested(LayoutCard card)
    {
        _layoutCanvas.RemoveAt(card);
        UpdateLayoutChrome();
    }

    /// <summary>点底栏控件：直接放到下一个空着的网格位。</summary>
    private void OnLayoutChipClicked(PaletteChip chip)
    {
        if (chip.InLayout)
            return;

        var (ratioX, y) = FindFreeLayoutSlot();
        var card = CreateLayoutCard(chip.Preset, ratioX, y);
        _layoutCanvas.AddAt(card, ratioX, y);
        UpdateLayoutChrome();
    }

    /// <summary>找第一个还空着的格子（3 列 × 3 行）；都占了就叠在最后一格，让用户自己拖开。</summary>
    private (double RatioX, double Y) FindFreeLayoutSlot()
    {
        var cards = _layoutCanvas.Children.OfType<LayoutCard>().ToList();
        var width = _layoutCanvas.Bounds.Width > 0 ? _layoutCanvas.Bounds.Width : 1000;
        var maxX = Math.Max(0, width - HomeCardLayout.CardWidth);
        var step = HomeCardLayout.CardWidth + 16;
        var columns = Math.Max(1, (int)Math.Floor(width / step));

        for (var row = 0; row < 3; row++)
        {
            for (var col = 0; col < Math.Min(columns, 4); col++)
            {
                var pixelX = col * step;
                var y = row * HomeCardLayout.RowStep;

                var occupied = cards.Any(card =>
                    Math.Abs(card.RatioX * maxX - pixelX) < HomeCardLayout.CardWidth * 0.6
                    && Math.Abs(card.Y - y) < HomeCardLayout.CardHeight * 0.6);

                if (!occupied)
                    return (maxX > 0.5 ? Math.Min(1, pixelX / maxX) : 0, y);
            }
        }

        return (LayoutCanvas.ClampRatio((Math.Min(columns, 4) - 1) * step / Math.Max(1, maxX)), HomeCardLayout.MaxY);
    }

    //  ==================== 罩内操作  ====================

    private void OnLayoutRestoreRecommended()
    {
        _layoutCanvas.ClearAll();

        var index = 0;
        foreach (var id in HomeCardCatalog.Recommended)
        {
            if (HomeCardCatalog.Find(id) is not { } preset)
                continue;

            var ratio = index * HomeCardLayout.GridColumnRatioStep;
            var card = CreateLayoutCard(preset, ratio, 0);
            _layoutCanvas.AddAt(card, ratio, 0);
            index++;
        }

        UpdateLayoutChrome();
    }

    private void OnLayoutClearCanvas()
    {
        if (_layoutCanvas.ItemCount == 0)
            return;

        _layoutCanvas.ClearAll();
        UpdateLayoutChrome();
    }

    //  ==================== 底栏拖拽  ====================

    private void BeginPaletteDrag(PaletteChip chip, Point local)
    {
        if (chip.InLayout || _layoutDragCard is not null)
            return;

        // 拖出来的瞬间就在画布上放一张同款卡片，指针走它就跟着走；松手落在画布外就撤销
        var card = CreateLayoutCard(chip.Preset, 0.5, 0);
        _layoutCanvas.AddAt(card, 0.5, 0);
        _layoutDragChip = chip;
        _layoutDragCard = card;
        MovePaletteDrag(chip, local);
    }

    private void MovePaletteDrag(PaletteChip chip, Point local)
    {
        if (_layoutDragCard is null || !ReferenceEquals(_layoutDragChip, chip))
            return;

        var point = ToCanvasPoint(chip, local);
        _layoutCanvas.SetPixelPosition(
            _layoutDragCard,
            point.X - HomeCardLayout.CardWidth / 2,
            point.Y - HomeCardLayout.CardHeight / 2);
    }

    private void EndPaletteDrag(PaletteChip chip, Point local)
    {
        if (_layoutDragCard is null || !ReferenceEquals(_layoutDragChip, chip))
            return;

        MovePaletteDrag(chip, local);

        var card = _layoutDragCard;
        _layoutDragChip = null;
        _layoutDragCard = null;

        if (!IsOverBoard(chip, local))
            _layoutCanvas.RemoveAt(card);

        UpdateLayoutChrome();
    }

    //  ==================== 坐标换算（框架没有现成的 TranslatePoint）  ====================

    /// <summary>指针在 chip 里的局部坐标 → 画布坐标（沿父链累加 Bounds，滚动偏移也已含在 Bounds 里）。</summary>
    private Point ToCanvasPoint(Element element, Point local)
    {
        var root = ToRoot(element, local);
        var origin = ToRoot(_layoutCanvas, new Point(0, 0));
        return new Point(root.X - origin.X, root.Y - origin.Y);
    }

    /// <summary>指针是否落在画布可见框（ScrollViewer 视口）里：用 root 坐标比较，滚动后依然准。</summary>
    private bool IsOverBoard(Element element, Point local)
    {
        var point = ToRoot(element, local);
        var origin = ToRoot(_layoutScroll, new Point(0, 0));
        return point.X >= origin.X && point.Y >= origin.Y
               && point.X <= origin.X + _layoutScroll.Bounds.Width
               && point.Y <= origin.Y + _layoutScroll.Bounds.Height;
    }

    private static Point ToRoot(Element element, Point local)
    {
        var point = local;
        for (var e = element; e is not null; e = e.Parent)
            point = new Point(point.X + e.Bounds.X, point.Y + e.Bounds.Y);

        return point;
    }
}
