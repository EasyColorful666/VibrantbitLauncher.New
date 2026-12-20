using VibrantbitLauncher.Services;

namespace VibrantbitLauncher.Pages;

/// <summary>
/// 「自定义布局」独立页：从底栏把预设卡片拖进画布，拖动卡片换位置，右上角 × 移除；
/// 点一下底栏卡片也能把它放到下一个空位。
///
/// <para>
/// 每次改动立刻写回 <see cref="AppSettings.HomeLayout"/> 并落盘 —— 没有「保存」按钮，
/// 回到启动页看到的就是这里摆好的样子（两处共用 <see cref="LayoutCanvas"/> 与同一份坐标）。
/// </para>
/// </summary>
public sealed class LayoutPage : ShellPage
{
    private readonly LayoutCanvas _canvas = new();
    private readonly List<PaletteChip> _chips = new();

    private ScrollViewer _boardScroll = null!;
    private TextBlock _emptyHint = null!;
    private WrapPanel _paletteHost = null!;

    /// <summary>正在从底栏拖出来、还没松手的卡片。</summary>
    private PaletteChip? _dragChip;
    private LayoutCard? _dragCard;

    public LayoutPage()
    {
        Load("Ui.Pages.LayoutPage.xaml");

        _boardScroll = Find<ScrollViewer>("boardScroll");
        _emptyHint = Find<TextBlock>("emptyHint");
        _paletteHost = Find<WrapPanel>("paletteHost");

        _boardScroll.Child = _canvas;

        foreach (var preset in HomeCardCatalog.All)
        {
            var chip = new PaletteChip(preset);
            chip.DragStarted += BeginPaletteDrag;
            chip.DragMoved += MovePaletteDrag;
            chip.DragEnded += EndPaletteDrag;
            chip.Clicked += OnChipClicked;
            _chips.Add(chip);
            _paletteHost.Add(chip);
        }

        LoadLayout();
        UpdateChrome();
    }

    public override void OnShown() => UpdateChrome();

    private void OnBack() => AppNavigation.GoBack();

    //  ==================== 读 / 写布局  ====================

    private void LoadLayout()
    {
        foreach (var slot in SettingsService.EnsureHomeLayout().ToList())
        {
            if (HomeCardCatalog.Find(slot.Id) is not { } preset)
                continue;

            if (_canvas.Children.OfType<LayoutCard>().Any(c => c.CardId == preset.Id))
                continue;

            var card = CreateCard(preset, slot.X, slot.Y);
            _canvas.AddAt(card, slot.X, slot.Y);
        }
    }

    private LayoutCard CreateCard(HomeCardPreset preset, double ratioX, double y)
    {
        var card = new LayoutCard(preset, _canvas)
        {
            RatioX = LayoutCanvas.ClampRatio(ratioX),
            Y = LayoutCanvas.ClampY(y)
        };

        card.DragCompleted += _ => SaveLayout();
        card.RemoveRequested += OnCardRemoveRequested;
        return card;
    }

    /// <summary>把画布里的卡片按当前顺序与坐标写回设置并落盘，底栏状态一起刷新。</summary>
    private void SaveLayout()
    {
        var slots = new List<HomeCardSlot>();
        foreach (var card in _canvas.Children.OfType<LayoutCard>())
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
        UpdateChrome();
    }

    private void UpdateChrome()
    {
        var placed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var card in _canvas.Children.OfType<LayoutCard>())
            placed.Add(card.CardId);

        foreach (var chip in _chips)
            chip.InLayout = placed.Contains(chip.Preset.Id);

        _emptyHint.IsVisible = _canvas.ItemCount == 0;
    }

    //  ==================== 添加 / 移除  ====================

    private void OnCardRemoveRequested(LayoutCard card)
    {
        _canvas.RemoveAt(card);
        SaveLayout();
    }

    /// <summary>点底栏卡片：直接放到下一个空着的网格位。</summary>
    private void OnChipClicked(PaletteChip chip)
    {
        if (chip.InLayout)
            return;

        var preset = chip.Preset;
        var (ratioX, y) = FindFreeSlot();
        var card = CreateCard(preset, ratioX, y);
        _canvas.AddAt(card, ratioX, y);
        SaveLayout();
    }

    /// <summary>找第一个还空着的格子（3 列 × 3 行）；都占了就叠在最后一格，让用户自己拖开。</summary>
    private (double RatioX, double Y) FindFreeSlot()
    {
        var cards = _canvas.Children.OfType<LayoutCard>().ToList();
        var width = _canvas.Bounds.Width > 0 ? _canvas.Bounds.Width : 1000;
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

    //  ==================== 页头操作  ====================

    private void OnRestoreRecommended()
    {
        ClearCanvasCore();

        var index = 0;
        foreach (var id in HomeCardCatalog.Recommended)
        {
            if (HomeCardCatalog.Find(id) is not { } preset)
                continue;

            var ratio = index * HomeCardLayout.GridColumnRatioStep;
            var card = CreateCard(preset, ratio, 0);
            _canvas.AddAt(card, ratio, 0);
            index++;
        }

        SaveLayout();
    }

    private void OnClearCanvas()
    {
        if (_canvas.ItemCount == 0)
            return;

        ClearCanvasCore();
        SaveLayout();
    }

    private void ClearCanvasCore()
    {
        foreach (var card in _canvas.Children.OfType<LayoutCard>().ToList())
            _canvas.RemoveAt(card);
    }

    //  ==================== 底栏拖拽  ====================

    private void BeginPaletteDrag(PaletteChip chip, Point local)
    {
        if (chip.InLayout || _dragCard is not null)
            return;

        // 拖出来的瞬间就在画布上放一张同款卡片，指针走它就跟着走；松手落在画布外就撤销
        var card = CreateCard(chip.Preset, 0.5, 0);
        _canvas.AddAt(card, 0.5, 0);
        _dragChip = chip;
        _dragCard = card;
        MovePaletteDrag(chip, local);
    }

    private void MovePaletteDrag(PaletteChip chip, Point local)
    {
        if (_dragCard is null || !ReferenceEquals(_dragChip, chip))
            return;

        var point = ToCanvasPoint(chip, local);
        _canvas.SetPixelPosition(
            _dragCard,
            point.X - HomeCardLayout.CardWidth / 2,
            point.Y - HomeCardLayout.CardHeight / 2);
    }

    private void EndPaletteDrag(PaletteChip chip, Point local)
    {
        if (_dragCard is null || !ReferenceEquals(_dragChip, chip))
            return;

        MovePaletteDrag(chip, local);

        var card = _dragCard;
        _dragChip = null;
        _dragCard = null;

        if (IsOverBoard(chip, local))
        {
            SaveLayout();
        }
        else
        {
            _canvas.RemoveAt(card);
            UpdateChrome();
        }
    }

    //  ==================== 坐标换算（框架没有现成的 TranslatePoint）  ====================

    /// <summary>指针在 chip 里的局部坐标 → 画布坐标（沿父链累加 Bounds，滚动偏移也已含在 Bounds 里）。</summary>
    private Point ToCanvasPoint(Element element, Point local)
    {
        var root = ToRoot(element, local);
        var origin = ToRoot(_canvas, new Point(0, 0));
        return new Point(root.X - origin.X, root.Y - origin.Y);
    }

    /// <summary>指针是否落在画布可见框（ScrollViewer 视口）里：用 root 坐标比较，滚动后依然准。</summary>
    private bool IsOverBoard(Element element, Point local)
    {
        var point = ToRoot(element, local);
        var origin = ToRoot(_boardScroll, new Point(0, 0));
        return point.X >= origin.X && point.Y >= origin.Y
               && point.X <= origin.X + _boardScroll.Bounds.Width
               && point.Y <= origin.Y + _boardScroll.Bounds.Height;
    }

    private static Point ToRoot(Element element, Point local)
    {
        var point = local;
        for (var e = element; e is not null; e = e.Parent)
            point = new Point(point.X + e.Bounds.X, point.Y + e.Bounds.Y);

        return point;
    }
}
