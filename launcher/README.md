# Windows 独立启动器 2.0.11.0

这是独立启动器的公开源码快照。历史版本按 launcher-v 加四段版本号打标签。仓库根目录保留早期联机工具及网关示例，两套客户端请分开构建。

## 工作流程

1. Standalone/Desktop.cs 与 Shell.xaml 负责图形界面，AutoUpdate.cs 验证版本清单和程序摘要。
2. Standalone/Existing.cs 识别已有游戏实例，Runtime.cs 查找 Java，Install.cs 和 Transfers.cs 校验及补齐运行文件。
3. ModCatalog.cs 与 ModSync.cs 校验整合包清单、迁移旧模组并保留个人配置。
4. Standalone/Addons.cs 单独验证附加资源签名、版本和文件摘要，在游戏启动时加载附加模组并将 ZIP 放入材质包目录。自行部署需要在 Standalone/AddonPublic.xml 放入资源签名公钥。
5. MinecraftConnect.cs 负责设备绑定和本地联机入口，RouteSession.cs 管理多条线路，RouteHistory.cs 记录延迟与切换情况。

## 自行构建

使用自己的服务域名、线路地址、SSH 主机公钥和 TLS 证书指纹替换示例值。使用独立的更新签名身份，重新生成公钥与模组清单。自建网关需与对应版本的线路协议一致。

快照只保留源码、构建脚本和依赖许可。运行库清单可用 Standalone/freeze.py 从自己的已校验实例生成。背景由 Standalone/valley.py 生成，皮肤适配、F8 快捷键和内置矿透材质包由 Standalone/build_layers.py 构建，依次传入游戏运行库目录、ECJ 编译器和当前整合包的 Fabric API JAR。另需准备图标、压缩库和与构建脚本匹配的资源。可执行文件、游戏与模组文件、部署配置、签名材料和用户数据均未包含。

Standalone/OriginalLauncher.cs 负责原路径升级。历史版本清单从空文件开始，由自建版本签名时写入。请在独立测试目录里运行升级测试。

原地更新验证成功后，仅保留对应启动文件的上一版备份。更新缓存只清理名称和摘要都能验证的旧副本。无法识别或正在使用的文件会保留。
