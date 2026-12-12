# MinecraftConnect

MinecraftConnect 让好友用本机地址连接自建的 Minecraft Java 服务器。玩家把联机工具显示的地址填进游戏，工具负责设备认证、选择公网线路和转发数据。服主通过邀请码管理玩家，在 Linux 上维护一套白名单和设备绑定记录。

**适配范围**　Windows 客户端 · Linux 网关 · Minecraft Java 26.4（协议 778）· 离线 UUID

[系统架构](#系统架构) · [首次绑定](#首次绑定) · [双线路切换](#双线路切换) · [账号与换机](#账号与换机) · [部署](#部署) · [验收与排障](#验收与排障) · [备份恢复](#备份恢复)

> 这是供自行部署的源码。仓库中的域名、证书指纹和 SSH 主机公钥使用示例值。服主需要准备游戏服务端、配置公网入口并编译客户端。玩家从自己服主提供的 `/mc` 页面下载对应版本。

## 系统架构

游戏客户端只连接自己电脑上的回环地址。Windows 工具把这条 TCP 连接转成两种公网传输中的一种。Linux 上的两个入口都把请求交给同一个验证网关，由它决定是否建立到游戏服的连接。

```mermaid
flowchart TB
    subgraph PC["玩家电脑 · Windows"]
        MC["Minecraft Java"] -->|"本机 TCP"| APP["MinecraftConnect.exe"]
        B["浏览器"] -->|"下载或唤起"| APP
    end
    subgraph NET["公网入口"]
        FRP["TCP 隧道"]
        CF["HTTPS / WebSocket 反向代理"]
    end
    subgraph HOST["游戏主机 · Linux"]
        TLS["mefrp_gate.py · 25568"]
        WEB["mc_web.py · 25567"]
        AUTH["invite_gate.py · 25565"]
        DB[("invites.sqlite3")]
        WL["whitelist.json"]
        GAME["Minecraft 服务端 · 25566"]
        TLS -->|"OPEN"| AUTH
        WEB -->|"CLAIM / MOVE / OPEN"| AUTH
        AUTH --> DB
        AUTH --> WL
        AUTH -->|"校验握手后转发"| GAME
        GAME -->|"加载白名单"| WL
    end
    B -->|"HTTPS /mc"| CF
    APP -->|"主线路 · TLS"| FRP
    FRP --> TLS
    APP -->|"首次绑定、换机或回退 · WSS"| CF
    CF --> WEB
```

**为什么有两个 25565？** 玩家电脑上的端口接收本机游戏连接。游戏主机上的同号端口接收网关协议，要求先验证设备。两者在不同机器上，游戏服本身监听主机的 `127.0.0.1:25566`。

| 位置 | 监听地址或路径 | 职责 |
| --- | --- | --- |
| 玩家电脑 | `127.0.0.1:25565` 或系统分配的空闲端口 | 接收游戏列表查询和登录连接 |
| 公网网站 | `/mc`、`/mc/`、`/mc/download` | 提供网页、程序下载和 WebSocket 入口 |
| 公网 TCP 隧道 | 示例 `relay.example.com:25569` | 透传加密连接到主机的 TLS 网关 |
| 游戏主机 | `127.0.0.1:25568` | 终止 TLS，接收已绑定设备的连接请求 |
| 游戏主机 | `127.0.0.1:25567` | 提供 HTTP 服务，在 WebSocket 与本机 TCP 之间转发 |
| 游戏主机 | `127.0.0.1:25565` | 处理邀请、换机、设备校验和 Minecraft 握手 |
| 游戏主机 | `127.0.0.1:25566` | 运行游戏世界、保存玩家数据、执行白名单规则 |

公网只需发布 HTTPS 网站和 TCP 隧道。**将游戏后端和验证网关绑定在回环地址上。** 直接把隧道指向游戏后端会绕过设备认证。部署时也要限制主机上的不受信任进程访问这些本地端口。

## 首次绑定

玩家第一次运行工具时，输入专属邀请码和游戏昵称。昵称区分大小写，允许 3–16 位英文字母、数字或下划线。工具在本地生成 32 字节随机凭证，并先将待确认的绑定信息加密保存。这样网络中断后还能用同一凭证重试。

```mermaid
sequenceDiagram
    actor Player as 玩家
    participant App as Windows 工具
    participant Web as WebSocket 入口
    participant Gate as 验证网关
    participant DB as SQLite
    participant Game as 游戏服务端
    Player->>App: 输入邀请码和昵称
    App->>App: 生成设备凭证，保存待确认记录
    App->>Web: CLAIM（邀请码、昵称、凭证）
    Web->>Gate: 转交登记请求
    Gate->>DB: 事务内预留邀请码和昵称
    Gate->>Gate: 计算离线 UUID，原子更新白名单
    Gate->>Game: 通过控制台管道执行 whitelist reload
    Game-->>Gate: 日志确认白名单已重载
    Gate->>DB: 激活绑定
    Gate-->>Web: OK
    Web-->>App: OK
    App->>App: 保存已绑定凭证，清除待确认邀请码
    App->>Gate: 经所选线路发送 OPEN
    Gate-->>App: 验证通过
    App-->>Player: 显示本次本机地址
```

### 从设备验证到进服

1. **登记身份。** [invite_gate.py](invite_gate.py) 的 `reserve()` 使用 SQLite 写事务预留昵称，检查已有绑定、OP、白名单、用户缓存和封禁记录。`claim()` 用临时文件替换白名单，通过 `paper-console.fifo` 发送命令，再从 `fabric-console.log` 读取重载结果。
2. **打开连接。** 每次连接都用 `OPEN` 提交设备凭证。网关对照凭证摘要、激活状态和白名单中的昵称及 UUID。收到 `OK` 只说明设备验证通过，游戏登录还有一次检查。
3. **区分服务器列表与真实登录。** `preface()` 读取 Minecraft 握手中的连接意图。状态查询只允许状态请求和可选 Ping。登录则检查协议号、登录包格式和昵称，实际昵称必须与设备绑定完全一致。
4. **双向转发。** 网关把已检查的首包交给游戏服，再并行转发两个方向的字节流。任一方向结束时，网关会收尾另一方向并移除会话。状态查询的 Pong 由验证网关返回，测速结果反映到网关的往返时间。

这也解释了为什么服务器列表能显示人数，进服时却可能被拒绝。列表查询不包含玩家昵称，登录包才包含待核对的身份。

## 双线路切换

[Windows 客户端](MinecraftConnect.cs) 的 `Register()` 负责启动时验证，`Relay()` 为每条游戏连接重新选择线路。首次登记和换机都依赖网站的 WSS 入口。完成绑定后，主线路可以独立验证设备。

| 场景 | 工具行为 |
| --- | --- |
| 主线路可用 | 连接 TCP 隧道，通过 TLS 1.2 校验证书指纹，再提交设备凭证 |
| 主线路建连超时 | 主线路有 5 秒总预算。超时后提示正在切换到 Cloudflare，并通过 WSS 重试 |
| 主线路发生其他连接错误 | 显示具体原因，并尝试 WSS |
| 凭证被明确拒绝 | 返回认证失败，要求处理绑定问题 |
| 主线路失败后的 30 秒内 | 当前工具进程里的新连接直接走备用线路。冷却期结束后，下次连接重新尝试主线路 |
| 已进服后线路中断 | 当前游戏会话结束。玩家重新加入时，工具再为新连接选择线路 |

主线路由 [mefrp_gate.py](mefrp_gate.py) 终止 TLS，隧道负责 TCP 透传。备用线路由 [mc_web.py](mc_web.py) 将二进制 WebSocket 消息转成字节流。两条线路都需要通过同一套设备和昵称检查。

### Windows 工具如何与网页配合

- **单实例与端口占用。** 工具用当前 Windows 用户的互斥锁识别重复启动，通过内存映射共享已验证的监听端口。默认端口被占用时，工具让系统直接分配空闲端口。按 **C** 复制窗口显示的完整地址。
- **网页唤起。** 验证成功后，工具把自身副本放入当前用户的应用数据目录，并登记 `friendsmc-mc://launch/`。之后可移动或删除最初下载的 EXE。网页打不开工具时，关闭旧窗口，再运行一次最新版恢复登记。
- **浏览器记忆。** [mc.html](mc.html) 使用浏览器本地存储记住用户是否标记过安装完成。这个标记只影响按钮显示。换浏览器后可以点「已装过？直接启动」。
- **本机凭证。** `friend.dat` 使用 Windows DPAPI 的当前用户范围保护。工具运行期间须保持窗口开启。换电脑时使用下文的换绑流程。

## 账号与换机

在游戏根目录以服务用户执行。第一条命令签发新邀请码，第二条为已绑定昵称签发一次性换机码。

```sh
python3 invite_gate.py issue
python3 invite_gate.py transfer PLAYER_NAME
```

| 操作 | 玩家提供 | 服务端处理 |
| --- | --- | --- |
| 首次绑定 | 未使用的邀请码和新昵称 | 写入白名单，确认重载后激活设备 |
| 普通玩家换电脑 | 原邀请码和原昵称，或有效换机码 | 替换设备凭证，取消旧凭证的现有会话 |
| OP 换电脑 | 一次性换机码和原昵称 | 校验签发时的旧绑定，事务提交后旧凭证失效 |
| 重发换机码 | 服主再次执行签发命令 | 该昵称的旧换机码失效，新码有效期 24 小时 |

**普通玩家的原邀请码也能用来换绑。** 请单独发送并妥善保存。签发换机码时，旧电脑仍可使用。新电脑成功提交后，如果确认消息丢失，只有已登记的新凭证可以重试同一次换机。

数据库 `invites.sqlite3` 的三张表分别记录邀请码与设备凭证摘要（`invites`）、换机码状态（`transfers`）和可选 SSH 公钥关联（`transport_keys`）。邀请码和设备凭证使用 SHA-256 摘要存储。游戏中的身份沿用昵称对应的离线 UUID，OP 权限由 `ops.json` 管理。

## 部署

### 1. 准备游戏主机

以下目录与脚本中的相对路径对应。示例使用专用 Linux 用户 `MineCraft`，主目录和游戏根目录均为 `/srv/MineCraft`。

```text
/srv/MineCraft/
├── invite_gate.py
├── MinecraftConnect.exe          # Windows 构建产物
├── server.properties
├── paper-console.fifo            # 控制台命令管道
├── fabric-console.log            # 游戏输出
├── world/
├── mc-web/
│   ├── mc_web.py
│   ├── mc.html
│   ├── p2p_probe.py
│   └── p2p.html
├── mc-mefrp/
│   └── mefrp_gate.py
└── mc-tailnet/
    ├── tls.crt
    └── tls.key
```

准备 Java 25、对应的 Fabric 服务端和 Python 3.10 或更高版本。完成游戏服务端的安装和许可流程。当前实现依赖离线 UUID，请核对自己的身份验证方案。以下是网关需要的监听和白名单设置。

```properties
server-ip=127.0.0.1
server-port=25566
white-list=true
enforce-whitelist=true
```

首次创建控制台管道。以下示例假设 Java 和 Fabric 文件采用 [恢复说明](minecraft-restore.txt) 中的目录布局。游戏进程会占用当前终端。

```sh
cd /srv/MineCraft
test -p paper-console.fifo || mkfifo -m 600 paper-console.fifo
./java25/bin/java -Xms1G -Xmx4G -jar fabric-26.4/fabric-server-launch.jar nogui \
  <>paper-console.fifo >>fabric-console.log 2>&1
```

### 2. 启动验证网关和网站

在游戏根目录执行以下命令。三个常驻服务各自使用独立终端或进程管理器。网页模块启动时会导入 P2P 诊断模块，因此还需要 `aiortc`。

```sh
python3 -m pip install aiohttp aiortc
python3 invite_gate.py serve
(cd mc-web && python3 mc_web.py)
(cd mc-mefrp && python3 mefrp_gate.py)
```

启动 TLS 网关前，先把证书和对应私钥放到上图位置，并限制私钥的读取权限。公网入口需要完成两项配置。

- **网站**　为域名启用 HTTPS，把 `/mc`、`/mc/` 和 `/mc/download` 代理到 `127.0.0.1:25567`。保留查询参数、POST 请求和 WebSocket 升级请求。只测网页能否打开，无法验证 WSS 转发。
- **TCP**　将对外 TCP 端口透传至 `127.0.0.1:25568`。客户端会检查这一端实际出示的证书。证书轮换后需重新计算指纹并分发更新版本。

### 3. 配置并编译客户端

| 源码位置 | 需要替换的示例值 |
| --- | --- |
| [MinecraftConnect.cs](MinecraftConnect.cs)、[TailTest.cs](TailTest.cs) | 把 `mc.example.com` 替换为网页域名，保留 `/mc` 路径 |
| [MinecraftConnect.cs](MinecraftConnect.cs) | 把 `relay.example.com` 和 `25569` 替换为隧道对外地址和端口 |
| [TailTest.cs](TailTest.cs) | 将 `REPLACE_WITH_CERTIFICATE_SHA256` 替换为叶证书 DER 字节的 SHA-256。主程序和测试程序共用此常量 |

在游戏主机上计算指纹，结果为无分隔符的大写十六进制字符串。

```sh
openssl x509 -in mc-tailnet/tls.crt -noout -fingerprint -sha256 | cut -d= -f2 | tr -d ':'
```

在安装了 .NET Framework 4.x 编译器的 64 位 Windows 上，从仓库根目录运行 [build.ps1](build.ps1)。

```powershell
.\build.ps1
```

将生成的 `MinecraftConnect.exe` 放到服务端游戏根目录。网站的下载处理器从 `mc-web` 的上一级目录读取主程序。配置过实际地址的构建产物应通过自己的分发渠道提供给玩家。

## 验收与排障

用普通测试账号按顺序验收。每一步都能缩小故障范围。

1. 在 `/mc` 下载工具并首次绑定。检查工具是否显示「已验证」，游戏白名单里是否出现对应昵称。
2. 按 **C** 复制地址，添加到游戏的多人列表。检查版本和人数，再实际进服、退出，核对服务端的加入和离开日志。
3. 在测试环境让主线路暂时不可达，重新连接。检查工具是否显示 Cloudflare 转发，再验证进服和退出。恢复主线路后，等冷却期结束再发起新连接。
4. 用同一 Windows 用户重新打开工具，确认重复启动显示相同地址。关闭工具后占用本机默认端口，再启动，确认复制结果包含新的端口。

| 现象 | 优先检查 |
| --- | --- |
| 网页正常，首次登记失败 | WSS 升级是否成功，验证网关是否监听，游戏日志中是否出现白名单重载确认 |
| 工具显示已验证，游戏登录失败 | 游戏昵称大小写、协议号 778、白名单中的 UUID，以及是否粘贴了当前端口 |
| 每次都走备用线路 | TCP 隧道目标、TLS 网关实际出示的证书和客户端内置指纹 |
| 网页启动没有响应 | 当前 Windows 用户的协议登记，浏览器是否允许打开应用，已安装副本是否存在 |
| 新电脑绑定失败 | 原昵称是否完全一致，账号是否为 OP，换机码是否过期或已被重新签发 |

## 备份恢复

[minecraft_backup.py](minecraft_backup.py) 与 [Supervisor 配置](minecraft-backup.conf) 提供独立的整服快照。默认每 6 小时备份一次，保留最近 12 份。部署前核对游戏根目录、独立挂载点 `/mnt/backups` 和密钥目录 `/etc/minecraft-recovery`。

1. **保存世界。** 在线服务器通过控制台执行 `save-all flush`，等待日志确认。若无法打开管道，脚本检查世界会话锁。
2. **复制状态。** 对世界及关键配置比较复制前后的文件状态，发现变动最多尝试三次。设备数据库通过 SQLite 备份接口复制，再执行完整性检查。
3. **加密和校验。** 打包服务目录与恢复说明，使用 OpenSSL CMS 加密。解密复核归档摘要，通过后再发布快照和校验清单。
4. **恢复演练。** 在隔离目录解包，核对玩家数据、白名单、OP 和设备绑定，再用独立回环端口启动恢复副本。正式切换前保留原目录。详细步骤见 [整服恢复说明](minecraft-restore.txt)。

备份包含私有运行数据。恢复需要匹配的解密私钥，请将密钥与归档分开保管。公网域名、隧道供应商账号和外部平台配置需要另行恢复。

## 可选诊断工具

以下功能需要单独配置。默认游戏连接只在 TCP 主线路与 WSS 备用线路之间选择。

- **双线路测速**　[MeTest.cs](MeTest.cs) 交替查询两条线路，各采样 12 次，报告成功次数、中位数和 P95。编译符号为 `ME_TEST`，下载文件名为 `MinecraftMeTest.exe`。
- **SSH 转发**　[DirectTransport.cs](DirectTransport.cs) 与 [ssh_authorized_key.py](ssh_authorized_key.py) 负责主机公钥校验与设备公钥授权。配置示例主机、端口、主机公钥和受限转发账号，只允许访问本机验证端口。编译符号为 `SSH_TEST`，文件名为 `MinecraftSSHTest.exe`。
- **Tailscale**　[tailnet/main.go](tailnet/main.go) 使用 tsnet 校验对端节点身份。[TailTest.cs](TailTest.cs) 提供客户端测试。部署前配置 Go 模块、tailscale.com 依赖以及网页服务中的 `ExampleOwner`。编译符号为 `TAIL_TEST`，文件名为 `MinecraftTailTest.exe`。
- **WebRTC**　[p2p_probe.py](p2p_probe.py) 签发 90 秒内有效的一次性票据，[p2p.html](p2p.html) 使用数据通道探测直连。信令成功与数据通道连通是两个独立的检查点。

如需发布前三种测试程序，参考构建脚本为编译器添加相应的 `/define` 参数和输出文件名，把程序放在 `mc-web` 目录。WebRTC 测试可通过主程序的 `--p2p` 参数启动。
