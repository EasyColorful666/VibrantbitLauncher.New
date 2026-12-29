using System.Collections.ObjectModel;
using VibrantbitLauncher.Services;

namespace VibrantbitLauncher.ViewModels.Pages;

/// <summary>
/// EasyTier 文字聊天页：状态映射 + 消息集合 + 输入发送。
/// 通信全在 <see cref="EasyTierChatService"/>，这里只负责 UI 线程同步与文案。
/// </summary>
public sealed class EasyTierChatViewModel : ObservableObject
{
    private readonly EasyTierChatService _chat;
    private readonly EasyTierService _easyTier;
    private bool _attached;

    private string _draft = string.Empty;
    private string _nickname;
    private string _statusMessage = "未启动";
    private string _statusLevel = "Idle";
    private string _onlineText = string.Empty;

    public EasyTierChatViewModel(EasyTierChatService chat, EasyTierService easyTier)
    {
        _chat = chat;
        _easyTier = easyTier;
        _nickname = chat.Nickname;

        SendCommand = new RelayCommand(Send);
        ClearCommand = new RelayCommand(Clear);

        _chat.EnsureStarted();
        Attach();
    }

    public ObservableCollection<EasyTierChatMessage> Messages { get; } = new();

    public RelayCommand SendCommand { get; }
    public RelayCommand ClearCommand { get; }

    /// <summary>挂上服务订阅并同步当前消息（页面显示时调用）。</summary>
    public void Attach()
    {
        if (_attached)
            return;

        _attached = true;
        _chat.Changed += OnChatChanged;
        _chat.MessageReceived += OnMessageReceived;
        SyncExisting();
        Refresh();
    }

    /// <summary>摘掉服务订阅（页面隐藏时调用）。</summary>
    public void Detach()
    {
        if (!_attached)
            return;

        _attached = false;
        _chat.Changed -= OnChatChanged;
        _chat.MessageReceived -= OnMessageReceived;
    }

    // ===== 属性 =====

    public string Draft
    {
        get => _draft;
        set
        {
            if (!SetProperty(ref _draft, value))
                return;
            OnPropertyChanged(nameof(CanSend));
        }
    }

    public string Nickname
    {
        get => _nickname;
        set
        {
            var value2 = (value ?? string.Empty).Trim();
            if (value2.Length > 20)
                value2 = value2[..20];
            if (!SetProperty(ref _nickname, value2))
                return;

            _chat.Nickname = value2;
        }
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public string StatusLevel
    {
        get => _statusLevel;
        private set => SetProperty(ref _statusLevel, value);
    }

    public string OnlineText
    {
        get => _onlineText;
        private set => SetProperty(ref _onlineText, value);
    }

    public bool HasMessages => Messages.Count > 0;
    public bool IsEmpty => Messages.Count == 0;

    /// <summary>本机组网且输入框有内容才允许发；没有好友时点发送会给出提示。</summary>
    public bool CanSend => _chat.IsNetworkReady && !string.IsNullOrWhiteSpace(_draft);

    // ===== 命令 =====

    private void Send()
    {
        var text = _draft;
        if (string.IsNullOrWhiteSpace(text))
            return;

        if (!_chat.Send(text))
        {
            StatusLevel = "Busy";
            StatusMessage = "还没有好友在同一个虚拟网络里，等对方也启动联机服务后再发。";
            return;
        }

        Draft = string.Empty;
    }

    private void Clear()
    {
        _chat.Clear();
        Messages.Clear();
        RaiseListState();
    }

    // ===== 服务同步 =====

    private void SyncExisting()
    {
        Messages.Clear();
        foreach (var message in _chat.Messages)
            Messages.Add(message);
        RaiseListState();
    }

    private void OnMessageReceived(EasyTierChatMessage message)
    {
        var dispatcher = Ui.Dispatcher;
        void Apply()
        {
            if (!Messages.Any(m => string.Equals(m.Id, message.Id, StringComparison.Ordinal)))
            {
                Messages.Add(message);
                while (Messages.Count > 300)
                    Messages.RemoveAt(0);
            }
            RaiseListState();
        }

        if (dispatcher is null || dispatcher.CheckAccess())
            Apply();
        else
            dispatcher.Post(Apply);
    }

    private void OnChatChanged()
    {
        var dispatcher = Ui.Dispatcher;
        if (dispatcher is null)
            return;

        if (dispatcher.CheckAccess())
            Refresh();
        else
            dispatcher.Post(Refresh);
    }

    private void Refresh()
    {
        var running = _easyTier.IsRunning;
        var ip = _easyTier.LocalVirtualIp;
        var peers = _chat.RemotePeerCount;

        OnlineText = $"{1 + peers} 人在线";

        if (!_chat.IsListening)
        {
            StatusLevel = "Danger";
            StatusMessage = $"文字聊天端口（{EasyTierChatService.ChatPort}）被其他程序占用，暂时收不到消息。关掉占用端口的程序后重开本页即可。";
        }
        else if (!running)
        {
            StatusLevel = "Idle";
            StatusMessage = "EasyTier 联机服务未启动：先到「多人」页启动服务并与好友组网，这里才能收发消息。";
        }
        else if (string.IsNullOrWhiteSpace(ip))
        {
            StatusLevel = "Busy";
            StatusMessage = "正在加入虚拟网络…";
        }
        else if (peers == 0)
        {
            StatusLevel = "Busy";
            StatusMessage = $"已进入虚拟网络（{ip}），等待好友加入…";
        }
        else
        {
            StatusLevel = "Ready";
            StatusMessage = $"已连接虚拟网络（{ip}），{peers} 位好友在线，直接发消息就行。";
        }

        OnPropertyChanged(nameof(CanSend));
        RaiseListState();
    }

    private void RaiseListState()
    {
        OnPropertyChanged(nameof(HasMessages));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(CanSend));
    }
}
