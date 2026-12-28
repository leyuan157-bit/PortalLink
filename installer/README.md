# 传送门 Link 安装程序

## 构建与验证

在 Windows x64 下使用 PowerShell 7 运行本目录的 `./build.ps1 -Test`。它创建测试用模拟客户端和临时 MSI，仅在 `test-build` 做文件模拟，校验打包内容、程序占用、路径冲突、预览和异常清理。它不会执行安装或卸载。MSI 规划测试使用 [Microsoft 的受限句柄](https://learn.microsoft.com/en-us/windows/win32/api/msi/nf-msi-msiopenpackageexw)和模拟安装路径，仅执行启动条件与成本计算。

正式构建要求上一级 `client/build/PortalLink.exe` 已经编译，文件版本为 0.3.2.0。运行 `./build.ps1` 后，仅交付 `build/PortalLink-Setup.exe`。Windows Installer 负责当前用户的开始菜单入口、卸载登记和升级回退。构建过程使用系统自带的 .NET Framework 4.8 编译器、makecab、expand、Windows Installer 数据库接口。每次构建生成新的产品标识和包标识，同一版本签名与部署请固定同一份构建产物。

内层 `PortalLink.msi` 可以单独部署，但直接运行 MSI 会跳过外层的原版进程检测、已有文件归属与路径检查、安装完成后的校验和启动勾选项。请勿把 MSI 和 EXE 作为两套公共安装包同时发放。

## 安装行为

- 仅当前 Windows 用户，要求普通权限。安装到 `%LOCALAPPDATA%\Programs\PortalLink`，添加「传送门 Link」开始菜单入口。
- 普通安装默认不启动。检测到原版正在运行时不提供启动选项。用户需要在使用新客户端前主动退出原版。
- 支持 `PortalLink-Setup.exe /S` 或 `PortalLink-Setup.exe --silent` 静默安装。支持 `PortalLink-Setup.exe --uninstall /S` 静默卸载，也可在 Windows 设置中卸载。
- 安装器不会创建服务、开机启动、网络规则或额外账户，不下载其他软件。与原版安装目录分离。安装和卸载均保留 `%LOCALAPPDATA%\PortalLink` 中的应用配置和已接收文件。要移除信任关系，请先在应用里解除配对。
- 遇到策略、文件占用、目录链接、未知文件或归属不明等情况，程序会停止操作。受限环境请联系管理员。退出码 0 表示成功，3010 表示 Windows 要求重启，其他返回码可对照 [Windows Installer 错误表](https://learn.microsoft.com/en-us/windows/win32/msi/error-codes)。

## 发布前

未执行真实安装、更新、回滚或卸载验证，尚未签名。请在隔离的干净 Windows 设备上对交付文件验证普通与静默安装、开始菜单、同版本重装、跨版本更新、受占用文件、拒绝降级、卸载和重装。签名时先签客户端，再生成 MSI 并在计算嵌入哈希之前签署 MSI，最后签署安装器并校验所有签名。签署后不得改动内层文件或重新构建客户端。正式发布前请将发布方信息调整为开发者实际的注册身份。

[微软每用户安装文档](https://learn.microsoft.com/en-us/windows/win32/msi/installation-context)和[安装包摘要标记](https://learn.microsoft.com/en-us/windows/win32/msi/word-count-summary)说明了当前用户和无需权限提升的配置。升级处理参考 [Windows Installer Upgrade 表](https://learn.microsoft.com/en-us/windows/win32/msi/upgrade-table)。
