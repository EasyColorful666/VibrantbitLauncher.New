# Microsoft 账户验证 AppID 备份

备份日期：2026-12-23

## 原 AppID（备份值）

```
f4c1c237-e68f-4866-a998-82f0db041c55
```

原使用位置（两处，均为 `MicrosoftAuthenticator` 构造参数）：

| 文件 | 用途 |
|---|---|
| `VibrantbitLauncher/ViewModels/Pages/AccountPageViewModel.cs` | 账户页「微软登录」设备码验证 |
| `VibrantbitLauncher/ViewModels/Pages/RunPageViewModel.cs` | 启动游戏前刷新微软账户 access token |

## 当前启用值

```
cfe4f2b4-c447-4f87-bc87-a4ccdae73007
```

## 回滚

把上面两处 `MicrosoftAuthenticator(...)` 的构造参数改回「原 AppID」即可；两端必须一致，否则登录成功但启动前刷新令牌会失败（或反过来）。

> 注意：AppID 必须与应用注册里配置的「移动和桌面应用程序」重定向 URI 相匹配（含 `https://login.microsoftonline.com/common/oauth2/nativeclient`），换 AppID 时 Azure 应用侧也要同步配好。
