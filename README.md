# LinkRoom

Windows 便携式 P2P 游戏联机工具。单 exe 发布，数据存储在 exe 同目录 `LinkRoomData/`。

**当前版本：[v1.18.0](https://github.com/WXFffff666/LinkRoom/releases/tag/v1.18.0) · Windows x64 · EasyTier 2.7.2**

**第一次联机先看：[校园网 / 双 NAT 操作指南](docs/CAMPUS-PLAY.md)。** 房主按实际游戏端口开房 → 分享完整邀请 → 客人选房主和 TCP/UDP → 游戏连 `127.0.0.1:显示的端口`。可用时 P2P；双方都不能入站时需要共同可达的授权节点。

主程序是自包含单 EXE，不用安装 .NET。引擎在**全新 Windows** 上仍需[官方 Npcap](https://npcap.com/#download)；本软件不内置或静默安装它。已有兼容运行库可复用。

本版[验收记录](docs/ACCEPTANCE-1.18.0.md)列出了真实跑通的路径和哪些场景尚未实测。

## 多语言（i18n）

- 界面文案通过 resx 提供中英双语：`src/LinkRoom.Core/Resources/Strings.resx`（默认中文）+ `Strings.en.resx`（英文）
- 设置 →「语言」可选 跟随系统 / 中文 / English（默认跟随系统：系统 UI 为 en\* 时用英文，否则中文），切换后需重启生效
- **范围说明**：本次迁移覆盖静态 XAML 文本与 MessageBox 静态文案；日志、聊天内容、诊断包保持中文；VM 动态状态文本（StatusText / StatusDetail / ConnectionQuality / ProgressText / 提示等）当前保持中文，留待后续迁移

## 功能

### 联机核心

- **创建/加入房间** — 8 位房间号 + 可选密码，支持 `linkroom://` 联机链接
- **QR 码联机** — 创建房间后自动生成二维码，好友扫码即可加入
- **短链分享** — 短码 + 完整联机链接，一键复制
- **双模式** — 轻量模式（无虚拟网卡）/ LAN 模式（虚拟网卡 + UDP 广播，MC 自动发现）
- **NAT 检测** — 并发 STUN 探测，支持自定义/远程 STUN 列表
- **共享节点中继** — 默认关闭；可填授权自有节点，历史默认候选为 `tcp://public.easytier.top:11010`
- **安全模式（E2EE）** — 默认开启：节点间独立协商加密密钥，中继也无法解密；可填写共享节点公钥锁定其身份（`peer_public_key`，填写后连接错误节点会被拒绝）。**注意：同一网络内所有节点必须一致开启安全模式（并保持相同版本），否则安全节点会拒绝未开启安全模式的节点**。公钥留空 = 仅加密、不验证共享节点身份（官方公共节点未发布固定公钥）。详见 `src/LinkRoom.Core/SPIKE-SECUREMODE.md`
- **UPnP** — 对称型 NAT 可启用端口映射（设置中可配置）
- **IPv6-only / SOCKS5** — 高级网络选项（设置页）
- **房间聊天** — 通过虚拟网 TCP（端口 15889）进行房间内文字聊天，无需额外服务器

### 连接与质量

- **连接质量面板** — P2P/中继、延迟、丢包、虚拟 IP
- **rx/tx 流量统计** — 质量面板实时显示上下行流量（EasyTier 接口采样）
- **P2P 路径可视化** — ASCII 路径图，展示 NAT → 策略 → 对端
- **虚拟 IP 复制 / 连接测速** — 一键复制虚拟 IP，TCP 测速到游戏端口
- **连接进度** — NAT 检测 → 路径选择 → 启动 EasyTier 分步进度条
- **自动重连** — 指数退避，可配置次数
- **进程守护** — 15 秒轮询 EasyTier 健康，异常自动恢复
- **Windows 通知** — 成员加入/离开、切换中继模式时 Toast 提醒

### 房间与管理

- **房间历史** — 最近 5 个房间快速重连
- **房间锁定** — 房主可锁定房间（**服务端强制** + 客户端提示，EasyTier ACL `default_action=2` 拒绝非房主成员）。启用时 host 会在生成的 EasyTier 配置中追加 `[acl.acl_v1]` 段（默认拒绝 + 单一允许规则 `source_groups=["room-owner"]`），并把 256-bit `group_secret` 编码进 `linkroom://` 分享链接的 `lock=...` 参数。客人必须使用该链接加入（`EasyTierConfigBuilder` 会自动把同 secret 写进自己的 TOML），否则 host 的入站链会丢弃连接。**配置一致性要求**：所有节点必须一致开启并携带同一 `group_secret`（锁定由服务端 ACL 强制执行，非仅客户端提示），否则 EasyTier 组校验失败。**新成员**在 host 开关锁定后需要重新生成链接并重连（secret 随每次开启轮换）。详见 `src/LinkRoom.Core/SPIKE-ACL.md`。
- **游戏端口识别** — 读取本机已知游戏的实际 TCP/UDP 端口与 PID，支持随机端口和手动填写；选定后用于本次邀请和轻量模式准入规则
- **Peer 列表** — 显示 NAT / 延迟 / cost，支持 Ping 全部
- **密码强度提示** — 实时评估密码安全性
- **配置导入/导出** — `.linkroom.json` 格式备份与恢复设置
- **MC Mod 检测** — 扫描 `.minecraft/mods` 目录
- **EasyTier 版本检查** — 对比 GitHub 最新 EasyTier 发布

### 工具与其他

- **GitHub 自动更新** — 启动时自动检查 / 手动检查，支持增量更新与一键重启安装；下载后强制校验 `.sha256` 完整性（校验失败不安装）
- **崩溃自动诊断** — 异常退出时自动打包诊断 zip，并预填 GitHub Issue 链接方便上报
- **首次运行向导** — 模式选择、自动更新、便携模式引导
- **CLI 模式** — `LinkRoom.exe --join ROOM --pass xxx --headless`
- **UI 美化** — Fluent 风格 38 色板（DynamicResource），深浅色一键切换
- **诊断导出 / Web 管理面板 / 插件 API**

## 自动更新

LinkRoom 会从 GitHub Releases 拉取最新版本：

| 触发方式 | 说明 |
|----------|------|
| 启动时自动检查 | 设置 →「启动时自动检查 GitHub 更新」（默认开启） |
| 手动检查 | 主界面「🔄 更新」/ 底部版本标签 / 设置页「立即检查更新」 |

更新对话框选项：

- **是** — 下载并自动重启安装
- **否** — 跳过此版本（不再提示）
- **取消** — 稍后提醒

**增量更新**：若 EasyTier 运行时版本未变，仅替换 exe，保留 `LinkRoomData/runtime/`，无需重新解压 EasyTier。

**完整性校验**：下载后与 GitHub Release 的 `.sha256` 边车文件比对哈希，校验失败（下载损坏或传输被篡改）不会安装，直接中止并提示。

更新文件缓存位置：`LinkRoomData/update/`

## 快速开始

1. 从 [Releases](https://github.com/WXFffff666/LinkRoom/releases) 下载 `LinkRoom-v*-win-x64.exe`
2. 双击运行，首次启动会弹出向导
3. **创建房间**：点击「创建房间」→ 分享房间号 / 二维码 / 联机链接
4. **加入房间**：输入房间号或粘贴 `linkroom://` 链接 →「加入房间」
5. 轻量模式：客人选房主与游戏协议，创建回环入口，然后在游戏连接界面填写面板给出的地址。LAN 模式才使用虚拟 IP 或游戏自身的局域网发现。

> LAN 模式需要**管理员权限**（右键 exe → 以管理员运行）。

## CLI 用法

```powershell
# 创建房间（无界面）
LinkRoom.exe --create --headless

# 加入房间
LinkRoom.exe --join ABCD1234 --pass mypass --headless

# LAN 模式 + 共享节点
LinkRoom.exe --create --lan-mode --shared-node --headless

# 最小化启动
LinkRoom.exe --minimized
```

## 数据目录

```
LinkRoom.exe
LinkRoomData/
├── runtime/2.7.2/    EasyTier 核心（wintun.dll 等）
├── config/           设置、STUN 缓存
├── logs/             滚动日志
├── temp/             临时 EasyTier 配置
├── update/           更新下载缓存与 manifest
├── diagnostics/      诊断包
└── plugins/          游戏插件 JSON
```

便携模式下以上目录位于 exe 同目录；关闭便携模式则使用 `%LocalAppData%\LinkRoom`。

## 构建

```powershell
# 自动下载 EasyTier（构建前若缺失）
.\tools\fetch-easytier.ps1

dotnet publish src\LinkRoom\LinkRoom.csproj -c Release
# 输出: src\LinkRoom\bin\Release\net10.0-windows\win-x64\publish\LinkRoom.exe
```

## 自动发布

推送 `v*` 标签即可触发 GitHub Actions 自动构建并发布 Release：

```bash
git tag v1.17.0 && git push origin v1.17.0
```

详见 [docs/RELEASE.md](docs/RELEASE.md)

## 版本历史

### v1.18.0

- 校园网：双 NAT 保留 TCP/UDP 候选；直连与实际中继状态区分，不把本机记录算作 P2P。可信节点新增绑定公钥的备用 IP，不动系统 DNS。
- 游戏：按 Windows 本机进程归属识别实际端口；轻量模式以只读配置建立客人回环入口，房主仅开放确认的游戏端口和聊天。
- 修复：启动等待引擎确实占有本实例 RPC 端口后才删除临时文件；不按进程名终止其他 EasyTier；修复配置层级、虚拟 IP 字段及锁定邀请传递。
- 供应链与隐私：固定下载包哈希，逐项校验六个内嵌文件；Npcap 不再随包分发；诊断导出清除房间锁、密码与私钥；载入设置不改开机启动项。源代码、测试和发布流程见 [发布指南](docs/RELEASE.md)。

### v1.17.1

**安全与加固**

- TOML 注入收尾：`StaticVirtualIp` 写入配置前统一转义（含全部 C0 控制字符 `\u00XX` 形式），保存/连接路径新增 IP 格式校验（空值 = DHCP 合法）
- 设置加载 catch 过滤扩展 `UnauthorizedAccessException` / `SecurityException`（AV/ACL 边缘不再崩溃）；保存 tmp 文件唯一化，防并发交错写损坏
- CI smoke 失败输出持久化（artifact + step summary 警告），push 触发忽略 docs 变更、移除冗余 pull_request 双构建
- 移除无效的 `Directory.Publish.props` 并修正 csproj 误导性注释

### v1.17.0

**平台**

- 升级 .NET 10 LTS（全部 4 个 csproj + CI + Release 工作流）

**全部修复（BUG-1 ~ BUG-17 摘要）**

- IPv6-only 场景 TOML 重复键解析错误、跨线程 UI 访问、CLI 启动时序、`RuntimeAssetExtractor` 原子解压等 17 项缺陷全部修复

**安全**

- 更新链 SHA256 完整性校验（release.yml 自动生成 `.sha256` 边车，`UpdateService` 校验失败不安装）
- PowerShell 注入修复、TOML 注入修复、temp 目录清理
- EasyTier 安全模式（E2EE，详见 v1.16.2 记录）与房间锁定服务端化（ACL，详见 v1.16.1 记录）
- 崩溃自动诊断：异常退出自动打包本地 zip + 预填 GitHub Issue

**功能**

- 游戏进程自动检测 + 一键开房（按游戏端口创建房间）
- 房间聊天（虚拟网 TCP，端口 15889）
- rx/tx 流量统计（连接质量面板）
- 中英双语 i18n（resx 114 key，跟随系统 / 手动切换，见上文「多语言（i18n）」）
- UI 美化（Fluent 38 色板 DynamicResource，深浅色切换）

### v1.16.0

- GitHub 自动/手动更新，增量更新，下载进度与重启安装
- QR 码联机、短链分享、虚拟 IP 复制、连接测速
- Windows Toast 通知（成员变动、中继切换）
- P2P 路径可视化、配置导入导出、MC Mod 检测
- IPv6-only、SOCKS5 代理、房间锁定（**v1.16.1 起改为服务端强制：EasyTier ACL**）、UPnP 可配置
- 首次运行向导、连接进度条、Peer 列表增强
- 配置校验、进程守护、STUN 缓存统一、设置即时保存
- 日志内存裁剪（300 条）、PublishReadyToRun 优化

### v1.16.1

- **房间锁定服务端化**：基于 EasyTier ACL（`[acl.acl_v1]` TOML 段，`default_action=2` 拒绝 + `room-owner` group 允许），spike 验证于 `src/LinkRoom.Core/SPIKE-ACL.md`。分享链接新增 `lock=...` 参数携带 256-bit `group_secret`；host 持久化 `RoomId → secret` 映射以支持断线重连
- 日志脱敏：扩展 `SecretRedactRegex` / `SettingsService.SanitizeLog` 覆盖 `group_secret`，避免 easytier-core 启动 dump 暴露密钥

### v1.16.2

- **EasyTier 安全模式**：默认开启 E2EE（`[secure_mode]` TOML 段 + 每实例持久化 X25519 密钥对），可选 `peer_public_key` 锁定共享节点公钥。spike 验证于 `src/LinkRoom.Core/SPIKE-SECUREMODE.md`（双节点 p2p 成功、错误公钥被拒、非安全节点被拒）。日志脱敏扩展覆盖 `local_private_key`

### v1.15.0

- 统一数据目录 `LinkRoomData/`、NAT 并发检测、自动重连
- LAN/轻量双模式、联机码、连接质量面板、房间历史
- 诊断导出、插件 API、密码强度、共享节点预填

## 引用项目

| 项目 | 用途 |
|------|------|
| [EasyTier](https://github.com/EasyTier/EasyTier) | P2P 核心 |
| [NatTypeTester](https://github.com/HMBSbige/NatTypeTester) | NAT 检测参考 |
| [OPL-WpfApp](https://github.com/Guailoudou/OPL-WpfApp) | 游戏联机 UI 参考 |
| [Stun.Net](https://github.com/HMBSbige/Stun.Net) | STUN 协议 |
| [QRCoder](https://github.com/codebude/QRCoder) | QR 码生成 |

## 许可与 LGPL-3.0 合规

- **LinkRoom**：MIT License
- **EasyTier**（P2P 核心）：LGPL-3.0。LinkRoom 以**独立程序**方式调用 EasyTier 运行时二进制（`easytier-core` 子进程），未修改/链接其库代码；该二进制内嵌于发布包，首次运行解压到 `LinkRoomData/runtime/<版本>/`（当前 `2.6.4/`）
- **替换机制**：如需替换或自行编译 EasyTier，直接手动覆盖 `LinkRoomData/runtime/<版本>/` 下对应二进制即可，LinkRoom 每次启动时检测并启动目录内的运行时，不强制使用内置版本
- **源码链接**：[EasyTier 源码](https://github.com/EasyTier/EasyTier)（LGPL-3.0）
- **其他引用项目**：见上方「引用项目」表；STUN/NAT 逻辑参考 MIT 许可项目
- **代码签名**：未配置代码签名证书（数字签名），此项列入后续计划，不影响功能使用
