# 映桥 · Windows 远程协助客户端

[下载 Windows x64 安装包和便携版](https://github.com/yaobowei/yingqiao-client/releases/latest) · [使用说明](docs/客户端使用.md) · [第三方组件](docs/第三方组件.md)

双方使用管理员分配的账号登录。共享方创建一次性邀请，双方核对验证码后由共享方决定是否接受及授予键鼠控制。可在共享时撤销控制或停止。禁止在未获对方同意的情况下使用。

![映桥登录页](docs/login.png)

## 本地构建

Windows x64、PowerShell 7。在仓库根目录依次运行以下命令。第一条下载便携 .NET 10 SDK 和 Zig，第二条构建 WPF 应用及 C++ 原生库，调用 WiX 生成当前用户安装包。已安装匹配工具链时可以跳过第一条。

```powershell
.\scripts\Bootstrap.ps1
.\scripts\Build-Client.ps1
```

生成的 MSI、ZIP 和 SHA-256 清单在 artifacts 目录。默认网关为 yq.wuxiany.com。客户端仅在内存中保留登录会话，凭证不会随邀请发送至其他服务器。当前公网版本使用加密中继。登录页不提供开放注册。此仓库只包含客户端和构建所需文件。
