# Windows 发布与验收

## 工具与输入

使用 Windows x64、.NET 10 SDK 和 PowerShell。版本唯一来源是根目录 `Directory.Build.props`，须与 Git 标签一致。应用、自动更新器与类库共用同一版本。发布 1.18.0 固定 EasyTier 2.7.2；如升级它，必须审核配置 schema、RPC 输出、许可、官方归档 SHA-256 和六个组件指纹并重跑联机测试。

`tools/fetch-easytier.ps1` 校验官方归档后仅提取准许随包的六个指定组件。**不将 Packet.dll 纳入仓库、CI artifact 或 Release**。不要把浏览器下载、用户数据、测试配置、开发者密钥或缓存提交到 GitHub。许可证副本在 `docs/licenses/` 并嵌入应用。

## 本地发布流程

```powershell
.\tools\fetch-easytier.ps1
dotnet restore LinkRoom.sln
dotnet test LinkRoom.sln -c Release --no-restore
dotnet publish src\LinkRoom\LinkRoom.csproj -c Release --no-restore -o publish\app
$p = Start-Process .\publish\app\LinkRoom.exe -ArgumentList '--offline-check' -Wait -PassThru -WindowStyle Hidden
$p.ExitCode
Get-Content .\publish\app\LinkRoomData\diagnostics\offline-check.json
```

- Windows 实际联机集成测试需要已合法安装的 Npcap。没有它的机器仍可构建、运行普通测试和启动界面；测试报告明确标出跳过的原生集成项。不能把跳过当作实测成功。
- 原生集成测试启动三个独立的真实引擎，只绑定本机、关闭 UPnP、外部 STUN 和 TUN，使用分别生成的临时身份；跟踪直连及强制中继，验证 TCP/UDP 合成游戏数据完整往返、未选端口拒绝及本机端口占用回退。不会测试第三方中转服务。
- 体检返回 0 = 已验内嵌运行时并由本机引擎接受配置；2 = 文件完整、缺少 Npcap；1 = 其他错误。安装器、驱动和公网测速不是此体检的一部分。
- 保留用户原来的 `LinkRoomData`。升级/回退时关应用、替换 EXE；回退到旧版前建议备份个人配置。只有用户明确点击自动更新时才替换运行中的应用。

## GitHub 发布闸门

1. 将完整源代码、测试与文档提交到独立分支；审查实际 diff 和测试结果后合并，不强推。确认打包的是最终提交，再构建 Release 模式的自包含 win-x64 单 EXE。
2. 用新目录运行单文件：验证文件版本、正常打开界面、无运行库时的提示、具备运行库时的体检结果。Windows 签名状态若为 NotSigned，要在发布记录中明确。
3. 原样复制同一 EXE 为兼容别名 `LinkRoom.exe` 和 `LinkRoom-vX.Y.Z-win-x64.exe`。两者均需**同名 .sha256**；另附 `SHA256SUMS.txt`。只有主程序 EXE 进 Release，不把整个 publish 目录上传。
4. 在最终提交创建草稿 Release，上传后从 GitHub **重新下载**到单独目录校验两个 EXE 字节、两份边车与总表。确认 Latest、标签目标和下载链接后才宣布完成。已有正式版不覆盖；修复使用新版本号。
5. 自动方式仍支持推送 v* 标签或手动触发 Release workflow。若同标签已经有本地发布的 Release，自动任务跳过，避免覆盖已验证产物。
