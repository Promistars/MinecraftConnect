# MinecraftConnect

给 Minecraft Java 版好友服使用的 Windows 联机工具和 Linux 服务端网关。客户端优先使用带证书校验的 TCP 转发，建连失败时自动切换到 WebSocket。首次使用邀请码绑定昵称，随后使用 Windows 当前用户加密保存的设备凭证。

## 准备自己的部署

源码使用示例域名与占位值。构建前请先配置自己的服务。仓库仅包含联机项目源码、图标和部署说明。游戏本体、存档、玩家信息、证书、转发商账号及预编译程序由部署者自行准备。

1. 在 Linux 上创建专用用户 MineCraft，示例主目录为 /srv/MineCraft。当前握手校验适配 Java 26.4（协议 778），网关使用离线 UUID。游戏服监听 127.0.0.1:25566，启用白名单。先完成游戏服务端自身的安装和许可流程。
2. 把 invite_gate.py 放在游戏根目录，创建 paper-console.fifo 并让游戏从管道读取控制台命令，将日志追加到 fabric-console.log。启动示例见 [恢复说明](minecraft-restore.txt)。在同一目录运行 python3 invite_gate.py serve。网关监听 127.0.0.1:25565，仅供受信任的转发服务访问。
3. 将 mc_web.py、mc.html、p2p_probe.py 和 p2p.html 放入 mc-web 子目录。用 Python 3.10 或更高版本安装 aiohttp 和 aiortc，在该目录运行 python3 mc_web.py。通过 HTTPS 反向代理将 /mc、/mc/ 和 /mc/download 路由到 127.0.0.1:25567，保留查询参数和 WebSocket 升级请求。
4. 把 mefrp_gate.py 放入 mc-mefrp 子目录，将自有 TLS 证书和私钥放在服务用户主目录的 mc-tailnet/tls.crt 和 mc-tailnet/tls.key。以服务用户运行 python3 mefrp_gate.py，把外部 TCP 隧道指向 127.0.0.1:25568。仅向外发布这个 TLS 入口和 HTTPS 网站。保护私钥和设备数据库。
5. 将 C# 文件中的 mc.example.com、relay.example.com 和 25569 改为自己的网页域名与 TCP 入口。将 TailTest.cs 中的 REPLACE_WITH_CERTIFICATE_SHA256 替换为 TLS 叶证书的 DER 字节 SHA-256（大写十六进制，无分隔符）。Windows 客户端和线路测试共用该指纹。证书更新时同步重新构建。

## 编译和联机

在安装 .NET Framework 4.x 编译器的 64 位 Windows 上，从源码目录运行：

~~~powershell
.\build.ps1
~~~

将生成的 MinecraftConnect.exe 放到服务端游戏根目录。打开 /mc 即可下载。首次运行输入服主分发的专属邀请码和游戏昵称。验证成功后按 C 复制实际地址，粘贴到游戏的多人连接界面。默认端口被占用时工具会自动分配端口。之后可以从网页启动已安装的工具。

## 账号管理

在游戏根目录以服务用户执行：

~~~sh
python3 invite_gate.py issue
python3 invite_gate.py transfer PLAYER_NAME
~~~

第一条生成新邀请码，第二条给已绑定的玩家签发一次性换机码。普通玩家也能使用原邀请码和相同昵称换绑。请将邀请码作为长期凭证私下保存。OP 换机须使用一次性换机码。

## 可选组件

- DirectTransport.cs 与 ssh_authorized_key.py 提供 SSH 转发测试。部署前设置 ssh.example.com、端口 2222、受限账号及 REPLACE_WITH_SSH_HOST_PUBLIC_KEY。只允许转发至本机验证入口。
- tailnet/main.go 与 TailTest.cs 用于 Tailscale 测试。自行配置 Go 模块与 tailscale.com 依赖，并把 mc_web.py 中的 ExampleOwner 改成受信任的管理账号。
- MeTest.cs 提供双线路测速。P2P 诊断使用浏览器 WebRTC 与 aiortc。独立诊断程序可在编译时分别定义 ME_TEST、SSH_TEST、TAIL_TEST，并以 mc_web.py 中的下载文件名保存到 mc-web 目录。
- minecraft_backup.py 和 minecraft-backup.conf 提供加密快照。安装前配置独立挂载盘、OpenSSL CMS 证书和私钥，并核对路径与权限。备份任务默认每 6 小时执行一次，保留最近 12 份。参见 [恢复说明](minecraft-restore.txt)。
