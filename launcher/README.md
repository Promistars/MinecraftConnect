# Windows 独立启动器 2.0.16.0

这是独立启动器的公开源码快照。历史版本按 launcher-v 加四段版本号打标签。仓库根目录保留早期联机工具及网关示例，两套客户端请分开构建。

## 工作流程

1. Standalone/Desktop.cs 与 Shell.xaml 负责图形界面，AutoUpdate.cs 验证版本清单和程序摘要。
2. Standalone/Existing.cs 识别已有游戏实例，Runtime.cs 查找 Java，Install.cs 和 Transfers.cs 校验及补齐运行文件。
3. ModCatalog.cs 与 ModSync.cs 校验整合包清单、迁移旧模组并保留个人配置。
4. Standalone/Addons.cs 单独验证附加资源签名、版本和文件摘要，在游戏启动时加载附加模组并将 ZIP 放入材质包目录。自行部署需要在 Standalone/AddonPublic.xml 放入资源签名公钥。
5. MinecraftConnect.cs 负责设备绑定和本地联机入口，RouteSession.cs 管理多条线路，RouteHistory.cs 记录延迟与切换情况。

## 自行构建

使用自己的服务域名、线路地址、SSH 主机公钥和 TLS 证书指纹替换示例值。使用独立的更新签名身份，重新生成公钥与模组清单。自建网关需与对应版本的线路协议一致。

快照保留源码、构建脚本、界面素材和依赖许可。运行库清单可用 Standalone/freeze.py 从自己的已校验实例生成。皮肤适配、F8 快捷键和内置矿透材质包由 Standalone/build_layers.py 构建，依次传入游戏运行库目录、ECJ 编译器和当前整合包的 Fabric API JAR。另需准备压缩库和与构建脚本匹配的资源。可执行文件、游戏与模组文件、部署配置、签名材料和用户数据均未包含。

Standalone/OriginalLauncher.cs 负责原路径升级。历史版本清单从空文件开始，由自建版本签名时写入。请在独立测试目录里运行升级测试。

原地更新验证成功后，仅保留对应启动文件的上一版备份。更新缓存只清理名称和摘要都能验证的旧副本。无法识别或正在使用的文件会保留。

窗口外沿随日夜主题变化，支持原生 Windows 圆角。聊天正文按可见昵称宽度排版，按 T 后把鼠标停在头像或昵称上可查看时间。只调整窗口大小时复用聊天图片。改变界面缩放后，已释放的预览可从游戏服重新加载。

聊天组件在构建时生成 36 个本地像素表情。收发双方更新后，按 T 点笑脸即可选用，消息只传表情标记。在线分组继续使用原模组的缓存和网络策略，列表及图标可从上游同一仓库的备用地址重试。源码包不含第三方表情图片。

## 聊天与截图

客户端只走游戏服务器直传。服务端和客户端都阻止视频上传，单张图片上限 2 MiB。公聊保存最近 500 条，每次加入最多补发 100 条。本机缓存按服务器和玩家身份分开。附件池最多 256 MiB，到期清理。

使用 Java 25 环境运行 `python ops/chat/build_policy.py <运行库目录> <ECJ文件> <Chat Upgrade 2.4.0的JAR> Standalone/chat-policy.jar`。启动器内嵌生成的组件。独立服务端也要放入该组件和同版本 Chat Upgrade，并将 ops/chat/server-media.json.example 复制为 config/chat-upgrade/server-media.json。运行期间生成的图片、聊天记录及账号数据不要提交。

## 桌面界面

Standalone/Appearance.cs 管理日夜配色、全窗口自绘标题栏及模组搜索。风车日景和夜景、草地方块图标均在构建时嵌入程序。点击官网在默认浏览器打开首页，已绑定的账号会自动申请一次性授权。授权失败仍能访问公开内容。衣柜按钮和 K 键打开衣柜。日夜偏好保存在用户本机，网页独立保存偏好。公开版使用示例字标。
