using System.ComponentModel;
using VibrantbitLauncher.Services;

namespace VibrantbitLauncher.Models;

/// <summary>
/// 资源详情页列表里的一条「可下载文件」。
///
/// <para>
/// 与搜索结果（<c>ModrinthMod</c>）的区别：那一条是一个**项目**，这一条是项目下的一个**具体文件**
/// （某个版本号、某种加载器、某个 jar）。下载、装进实例、装成新实例都作用在这一层。
/// </para>
///
/// <para>
/// 按钮显隐两个属性必须带通知：切换「目标实例」或筛选条件变化后要当场重算，
/// 否则会出现「明明选了个 Fabric 实例，Forge 那几行还挂着『添加到实例』」。
/// </para>
/// </summary>
public class ModFileEntry : INotifyPropertyChanged
{
    /// <summary>卡片标题：优先版本名，没有就用文件名。</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>
    /// 下载地址。
    ///
    /// <para>
    /// 可写而不是 <c>init</c>：CurseForge 的文件如果作者关掉了第三方分发，
    /// 列表接口给的 <c>downloadUrl</c> 就是 null，要等用户真的点下载时
    /// 再去 <c>/download-url</c> 问一次（那个接口也不一定给）。
    /// </para>
    /// </summary>
    public string DownloadUrl { get; set; } = string.Empty;

    /// <summary>来源标记：<c>curseforge</c> 表示这条来自 CurseForge，两条下载路径不一样。</summary>
    public string Source { get; init; } = string.Empty;

    /// <summary>CurseForge 的项目 id（项目 id 与文件 id 成对使用，用来现取下载地址）。</summary>
    public int CurseForgeProjectId { get; init; }

    /// <summary>CurseForge 的文件 id。</summary>
    public int CurseForgeFileId { get; init; }

    /// <summary>文件名（不含路径）。既用于落盘，也在 Modrinth 没给 game_versions 时兜底筛版本。</summary>
    public string FileName { get; init; } = string.Empty;

    /// <summary>文件字节数；未知为 0。给「已存在就跳过 / 下完体积核对」用。</summary>
    public long Size { get; init; }

    /// <summary>SHA1；未知为 null。有值时会核一遍，挡住转发站塞回来的半截文件。</summary>
    public string? Sha1 { get; init; }

    /// <summary>Modrinth 给该文件标注的加载器标签（fabric / forge / neoforge / quilt …）。</summary>
    public List<string> RequiredLoaders { get; init; } = new();

    /// <summary>Modrinth 给该文件标注的支持版本号列表。</summary>
    public List<string> GameVersions { get; init; } = new();

    /// <summary>界面上一句「需要什么加载器」，例如 <c>Fabric / Quilt</c>。</summary>
    public string LoaderHint { get; set; } = string.Empty;

    /// <summary>是否显示加载器标注（只有模组需要，资源包 / 光影不显示）。</summary>
    public bool ShowLoaderHint { get; set; }

    /// <summary>界面上那句「游戏版本：1.20.1 / 1.20.2 …」，版本太多时只列前几个。</summary>
    public string VersionHint { get; set; } = string.Empty;

    /// <summary>完整版本清单（鼠标悬停时显示）。</summary>
    public string VersionTooltip { get; set; } = string.Empty;

    /// <summary>是否显示游戏版本那一行。</summary>
    public bool ShowVersionHint { get; set; }

    /// <summary>Modrinth 为这个版本声明的必需依赖（只有模组有值）。</summary>
    public List<ModrinthApi.VersionDependency> RequiredDependencies { get; init; } = new();

    /// <summary>卡片上那句「必需依赖：A、B …」。</summary>
    public string DependencyHint { get; set; } = string.Empty;

    /// <summary>完整依赖名称列表（悬停提示）。</summary>
    public string DependencyTooltip { get; set; } = string.Empty;

    /// <summary>是否显示依赖那一行。</summary>
    public bool ShowDependencyHint { get; set; }

    private bool _showInstallModpackButton;

    /// <summary>
    /// 是否显示「安装整合包」（只有整合包文件为 true）。
    /// 整合包的安装语义是新建一个实例，不是往已有实例拷文件，所以与「添加到实例」互斥。
    /// </summary>
    public bool ShowInstallModpackButton
    {
        get => _showInstallModpackButton;
        set
        {
            if (_showInstallModpackButton == value)
                return;

            _showInstallModpackButton = value;
            OnPropertyChanged(nameof(ShowInstallModpackButton));
        }
    }

    private bool _showInstanceButton;

    /// <summary>是否显示「添加到实例」（选中的实例能装这个文件时为 true）。</summary>
    public bool ShowInstanceButton
    {
        get => _showInstanceButton;
        set
        {
            if (_showInstanceButton == value)
                return;

            _showInstanceButton = value;
            OnPropertyChanged(nameof(ShowInstanceButton));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged(string name)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
