using System.Collections.Specialized;
using System.ComponentModel;
using VibrantbitLauncher.ViewModels.Pages;

namespace VibrantbitLauncher.Pages;

/// <summary>
/// 版本管理：某个实例下的模组与存档。
///
/// <para>
/// 从启动页的「版本设置」带着版本号进来，也可以从运行页跳过来。
/// 模组列表的勾选框是"启用 / 禁用"的唯一开关 —— 勾掉即把 .jar 改名为 .jar.disabled，
/// 逻辑在 ViewModel 里，这里只负责把勾选写回去。
/// </para>
/// </summary>
public sealed class VersionsPage : ShellPage
{
    private readonly VersionManageViewModel _vm = new();

    private PageHeader _header = null!;
    private Button _modsTab = null!;
    private Button _savesTab = null!;
    private TextBlock _gameDir = null!;
    private Grid _modsToolbar = null!;
    private Grid _savesToolbar = null!;
    private TextBlock _modCount = null!;
    private TextBlock _saveCount = null!;
    private TextBox _modSearch = null!;
    private ListView _modsList = null!;
    private ListView _savesList = null!;
    private TextBlock _emptyHint = null!;

    private bool _savesMode;

    public VersionsPage()
    {
        Load("Ui.Pages.VersionsPage.xaml", _vm);

        _header = Find<PageHeader>("header");
        _modsTab = Find<Button>("modsTab");
        _savesTab = Find<Button>("savesTab");
        _gameDir = Find<TextBlock>("gameDirText");
        _modsToolbar = Find<Grid>("modsToolbar");
        _savesToolbar = Find<Grid>("savesToolbar");
        _modCount = Find<TextBlock>("modCountText");
        _saveCount = Find<TextBlock>("saveCountText");
        _modSearch = Find<TextBox>("modSearchBox");
        _modsList = Find<ListView>("modsList");
        _savesList = Find<ListView>("savesList");
        _emptyHint = Find<TextBlock>("emptyHint");

        _modSearch.TextChanged += text => _vm.ModSearchText = text;

        _vm.Mods.CollectionChanged += OnModsChanged;
        _vm.Saves.CollectionChanged += OnSavesChanged;
        _vm.PropertyChanged += OnVmChanged;
    }

    public override void OnShown()
    {
        Shell.RowMaterialized = HookRow;

        _vm.LoadCommand.Execute(null);
        SyncAll();
    }

    public override void OnHidden()
    {
        Shell.RowMaterialized = null;

        // VM 是页面私有的，但消息注册是静态的：不注销的话，
        // 每次重进本页都会多一个"幽灵"实例继续收版本号。
        CommunityToolkit.Mvvm.Messaging.WeakReferenceMessenger.Default.UnregisterAll(_vm);

        _vm.Mods.CollectionChanged -= OnModsChanged;
        _vm.Saves.CollectionChanged -= OnSavesChanged;
        _vm.PropertyChanged -= OnVmChanged;
    }

    /// <summary>给行里的勾选框补初始值并订阅变化（框架的绑定只做单向赋值，做不到这个）。</summary>
    private void HookRow(Element element)
    {
        if (element is not CheckBox box || box.DataContext is not ModItem mod)
            return;

        // 模板里只有一个 CheckBox，认类型 + 数据上下文就够，不用再猜名字。
        box.IsChecked = mod.IsEnabled;
        box.Changed += value =>
        {
            if (mod.IsEnabled != value)
                mod.IsEnabled = value;
        };
    }

    private void OnModsChanged(object? sender, NotifyCollectionChangedEventArgs e) => SyncMods();

    private void OnSavesChanged(object? sender, NotifyCollectionChangedEventArgs e) => SyncSaves();

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(VersionManageViewModel.CurrentVersion):
                _header.Title = string.IsNullOrEmpty(_vm.CurrentVersion) ? "实例" : _vm.CurrentVersion;
                break;

            case nameof(VersionManageViewModel.GameDir):
                _gameDir.Text = _vm.GameDir;
                break;

            case nameof(VersionManageViewModel.ModCountText):
                _modCount.Text = _vm.ModCountText;
                break;

            case nameof(VersionManageViewModel.SaveCountText):
                _saveCount.Text = _vm.SaveCountText;
                break;
        }
    }

    private void SyncAll()
    {
        _header.Title = string.IsNullOrEmpty(_vm.CurrentVersion) ? "实例" : _vm.CurrentVersion;
        _gameDir.Text = _vm.GameDir;
        _modCount.Text = _vm.ModCountText;
        _saveCount.Text = _vm.SaveCountText;

        SyncMods();
        SyncSaves();
        ApplyTab();
    }

    private void SyncMods()
    {
        // 先取快照：Mods 是 ViewModel 在后台扫描线程里补的，
        // 直接 foreach 会撞 "Collection was modified"（冒烟偶发抓到过）。
        var mods = _vm.Mods.ToList();

        _modsList.Items.Clear();
        foreach (var mod in mods)
            _modsList.Items.Add(mod);

        _modsList.Refresh();
        _modCount.Text = _vm.ModCountText;
        UpdateEmptyHint();
    }

    private void SyncSaves()
    {
        var saves = _vm.Saves.ToList();

        _savesList.Items.Clear();
        foreach (var save in saves)
            _savesList.Items.Add(save);

        _savesList.Refresh();
        _saveCount.Text = _vm.SaveCountText;
        UpdateEmptyHint();
    }

    private void UpdateEmptyHint()
    {
        var count = _savesMode ? _savesList.Items.Count : _modsList.Items.Count;

        _emptyHint.IsVisible = count == 0;
        _emptyHint.Text = _savesMode ? "没有找到存档" : "没有找到模组";
    }

    /// <summary>两个标签的选中态：选中的那个用主按钮外观，另一个退成次级。</summary>
    private void ApplyTab()
    {
        _modsList.IsVisible = !_savesMode;
        _savesList.IsVisible = _savesMode;
        _modsToolbar.IsVisible = !_savesMode;
        _savesToolbar.IsVisible = _savesMode;

        _modsTab.Kind = _savesMode ? ButtonKind.Standard : ButtonKind.Primary;
        _savesTab.Kind = _savesMode ? ButtonKind.Primary : ButtonKind.Standard;

        _modsTab.InvalidateRender();
        _savesTab.InvalidateRender();

        UpdateEmptyHint();
    }

    //  ==================== 事件  ====================

    private void OnModsTab()
    {
        _savesMode = false;
        ApplyTab();
    }

    private void OnSavesTab()
    {
        _savesMode = true;
        ApplyTab();
    }

    private void OnBack() => AppNavigation.GoBack();

    private void OnRefresh() => _vm.RefreshCommand.Execute(null);

    private void OnOpenGameFolder() => _vm.OpenGameFolderCommand.Execute(null);

    private void OnImportMods() => _vm.ImportModsCommand.Execute(null);

    private void OnEnableAllMods() => _vm.EnableAllModsCommand.Execute(null);

    private void OnDisableAllMods() => _vm.DisableAllModsCommand.Execute(null);

    private void OnOpenModsFolder() => _vm.OpenModsFolderCommand.Execute(null);

    private void OnImportSaveFolder() => _vm.ImportSaveFolderCommand.Execute(null);

    private void OnImportSaveZip() => _vm.ImportSaveZipCommand.Execute(null);

    private void OnOpenSavesFolder() => _vm.OpenSavesFolderCommand.Execute(null);

    private void OnOpenModFolder(Button sender)
    {
        if (sender.ResolveDataContext() is ModItem mod)
            _vm.OpenModFolderCommand.Execute(mod.FolderPath);
    }

    private void OnDeleteMod(Button sender)
    {
        if (sender.ResolveDataContext() is ModItem mod)
            _vm.DeleteModCommand.Execute(mod);
    }

    private void OnOpenSaveFolder(Button sender)
    {
        if (sender.ResolveDataContext() is SaveItem save)
            _vm.OpenSaveFolderCommand.Execute(save.FolderPath);
    }

    private void OnExportSave(Button sender)
    {
        if (sender.ResolveDataContext() is SaveItem save)
            _vm.ExportSaveCommand.Execute(save);
    }

    private void OnRenameSave(Button sender)
    {
        if (sender.ResolveDataContext() is SaveItem save)
            _vm.BeginRenameSaveCommand.Execute(save);
    }

    private void OnDeleteSave(Button sender)
    {
        if (sender.ResolveDataContext() is SaveItem save)
            _vm.DeleteSaveCommand.Execute(save);
    }
}
