# MinecraftConnect

[玩家指南与网页前端](web/) · [客户端模组清单](mods/)

网页、整合包和启动器分别按 web-v、mods-v 和 launcher-v 打标签。公开快照只包含脱敏后的源码或清单，不含玩家数据和正式部署凭证。

最新的 [Windows 独立启动器源码](launcher/) 按版本归档。可在 Git 标签中选择 launcher-v 开头的历史快照。下文说明根目录的早期联机工具及配套网关。

MinecraftConnect 让好友用本机地址连接自建的 Minecraft Java 服务器。玩家把联机工具显示的地址填进游戏，工具负责设备认证、选择公网线路和转发数据。服主通过邀请码管理玩家，在 Linux 上维护一套白名单和设备绑定记录。

**适配范围**　Windows 客户端 · Linux 网关 · Minecraft Java 26.4（协议 778）· 离线 UUID

[系统架构](#系统架构) · [首次绑定](#首次绑定) · [线路选择](#线路选择) · [联机工具](#联机工具) · [网页授权](#网页授权) · [账号与换机](#账号与换机) · [部署](#部署) · [验收与排障](#验收与排障) · [备份恢复](#备份恢复)

> 这是供自行部署的源码。仓库中的域名、转发端口和证书指纹使用示例值。服主需要准备游戏服务端、配置公网入口并编译客户端。玩家从自己服主提供的 `/mc` 页面下载对应版本。

## 系统架构

游戏客户端只连接自己电脑上的回环地址。Windows 工具先验证设备，再为每条新连接选择受限 SSH、TCP 隧道或加密 WebSocket。三种路径都到达同一个 Linux 验证网关。网关核对设备和游戏握手，再把流量交给后端。浏览器可以独立访问网页，不需要先进入游戏。

```mermaid
flowchart TB
    subgraph PC["玩家电脑 · Windows"]
        MC["Minecraft Java"] -->|"本机 TCP"| APP["MinecraftConnect.exe"]
        B["浏览器"] -->|"下载或唤起"| APP
    end
    subgraph NET["公网入口"]
        SSH["可选 · 受限 SSH 转发"]
        FRP["最多三条 TCP 隧道"]
        CF["HTTPS / WebSocket 反向代理"]
    end
    subgraph HOST["游戏主机 · Linux"]
        TLS["mefrp_gate.py · 25568"]
        WEB["mc_web.py · 25567"]
        AUTH["invite_gate.py · 25565"]
        DB[("invites.sqlite3")]
        WL["whitelist.json"]
        GAME["Minecraft 服务端 · 25566"]
        WEB -->|"设备会话"| HUB["生存手册和皮肤衣柜"]
        HUB -->|"核验绑定"| DB
        TLS -->|"OPEN"| AUTH
        WEB -->|"CLAIM / MOVE / SSHKEY / OPEN"| AUTH
        AUTH --> DB
        AUTH --> WL
        AUTH -->|"校验握手后转发"| GAME
        GAME -->|"加载白名单"| WL
    end
    B -->|"HTTPS /mc"| CF
    APP -->|"优先尝试"| SSH
    SSH -->|"仅转发到回环网关"| AUTH
    APP -->|"按测量结果选择 · TLS"| FRP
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

基础部署只需发布支持 WebSocket 的 HTTPS 网站。TCP 隧道和受限 SSH 转发可按需要启用。**将游戏后端和验证网关绑定在回环地址上。** 直接把隧道指向游戏后端会绕过设备认证。部署时也要限制主机上的不受信任进程访问这些本地端口。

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
4. **双向转发。** 网关把已检查的首包交给游戏服，再并行转发两个方向的字节流。任一方向结束时，网关会收尾另一方向并移除会话。状态查询的 Pong 由验证网关返回，列表显示的延迟反映到网关的往返时间。

这也解释了为什么服务器列表能显示人数，进服时却可能被拒绝。列表查询不包含玩家昵称，登录包才包含待核对的身份。

## 线路选择

首次绑定、换机和登记直连公钥都需要网站的 WSS 入口。已绑定后，[客户端](MinecraftConnect.cs) 在启动验证和每次游戏连接时按下表选择线路。

| 顺序 | 入口 | 何时使用 |
| --- | --- | --- |
| 1 | [受限 SSH](DirectTransport.cs) | Windows 自带的 OpenSSH 客户端可用，已配置主机公钥且目标可达时，尝试转发到验证网关 |
| 2 | [TCP 隧道](mefrp_gate.py) | 配置了 TLS 证书指纹后，对三条线路并行采样，再按可用性和延迟选择。连接失败会尝试下一条 |
| 3 | [WSS](mc_web.py) | 直连和 TCP 均不可用时，通过网站转发二进制消息 |

未用直连时，工具每 45 秒复查转发线路。每次成功测量按旧值 45%、新值 55% 计算延迟。当前线路健康且处于正常使用状态时，新线路的优势要超过 12 毫秒和当前延迟的 15% 两者中的较大值，才会成为后续连接的首选。

**切换只影响新连接。** 正在游玩的 TCP 连接不会因测速结果变化被拆掉。遇到掉线，重新加入即可重新选路。设备凭证被拒绝时应处理绑定问题，所有入口都会核验同一身份。

## 联机工具

- **第一次运行**　绑定成功后，联机工具将副本写入当前 Windows 用户的应用数据目录，登记 `friendsmc-mc://launch/`。原下载文件可以移动或删除。网页唤起无响应时，关闭工具后重新运行最新版。
- **端口和进服**　同一用户重复启动会显示已有窗口的监听地址。默认端口被占用时由系统分配空闲端口。按 **C** 复制实际地址。工具需要在游戏期间保持运行，设备凭证保存在 Windows DPAPI 保护的 `friend.dat` 中。
- **关联 PCL2**　先准备 Java 25、Minecraft Java 版 26.4、Fabric Loader 0.20.1 和 Fabric API 0.169.3+26.4。选中实例并退出游戏和 PCL，按 **P** 关联本地启动器。缺少相符的实例时，[PclBridge.cs](PclBridge.cs) 会打开启动器供手动安装，最长复查 15 分钟。按 **I** 查看手动安装说明，按 **R** 重置联动设置。
- **重连**　确认自动加入后，工具会更新实例的服务器列表，PCL 退出时恢复临时设置。只退出了世界时可在多人游戏中直接重连。端口变化时，按 **L** 同步已关联实例的列表，或按 **C** 手动粘贴本次地址。
- **模组**　启用签名清单后，按 **P** 可复查并补装，按 **M** 可导出整合包。先确认实例目录和文件清单。[ModSync.cs](ModSync.cs) 处理补装和冲突，[ServerList.cs](ServerList.cs) 更新多人列表。

## 网页授权

[生存手册](community.js) 与 [皮肤衣柜](closet.js) 共用一份设备授权。两种入口适合不同场景。

| 入口 | 页面行为 |
| --- | --- |
| 网页里的「用联机工具授权」 | 原标签页停留在所选栏目。首次配对时只在网页和工具弹窗的 6 位数字一致时确认。请求 90 秒有效 |
| 工具按 **K** | 默认浏览器打开衣柜。网页立即从地址栏移除一次性票据，在手册地图、在线名单和衣柜加载期间校正衣柜标题位置。用户主动滚动后立即停止校正 |

[closet.py](closet.py) 在服务端验证来源、浏览器会话和设备绑定。浏览器使用 Secure、HttpOnly Cookie。一般会话为 12 小时，配对有效期最长 30 天，服务重启会清空内存会话。[community.py](community.py) 另外核对服主身份和最近 15 分钟的授权。其他 OP 也不能进入服主管理。服主授权过期时，在原栏目重新授权即可。

网页首页公开显示在线昵称和头像。地图、共享坐标与成员信息需要授权。上传的 64 × 64 PNG 可先在网页预览并保存。首次穿上新皮肤时，[签名模块](signed_skins.py) 会将图片送到 MineSkin，成功后复用签名。预览使用随源码提供的 [skinview3d](skinview3d.js)，其许可说明保留在文件开头。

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

日常绑定和换机使用 `invites.sqlite3` 中的两张表。`invites` 保存昵称、激活状态以及邀请码和设备凭证的 SHA-256 摘要，`transfers` 记录换机码摘要、签发时的设备绑定、到期时间和使用状态。游戏中的身份沿用昵称对应的离线 UUID，OP 权限由 `ops.json` 管理。启用直连时，第三张表 `transport_keys` 记录与设备凭证关联的 SSH 公钥。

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
│   └── …                       # 网页服务导入的配套模块
├── mc-mefrp/
│   └── mefrp_gate.py
└── mc-tailnet/
    ├── tls.crt
    └── tls.key
```

准备 Java 25、对应的 Fabric 服务端和 Python 3.10 或更高版本。完成游戏服务端的安装和许可流程。示例要求后端使用离线 UUID，与按昵称生成的白名单身份一致。使用在线 UUID 的后端需要配套调整身份映射。务必只让受信任的网关访问游戏端口。以下为监听和白名单设置。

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

在源码根目录复制运行所需文件。使用服务进程实际使用的 Python 环境安装依赖。`mc-web` 要能读取上一级目录的白名单、绑定数据库、控制台日志和管道。

```sh
mkdir -p /srv/MineCraft/mc-web /srv/MineCraft/mc-mefrp
cp invite_gate.py /srv/MineCraft/
cp mc_web.py *_probe.py closet.py signed_skins.py community.py *.html *.css *.js /srv/MineCraft/mc-web/
cp mefrp_gate.py /srv/MineCraft/mc-mefrp/
python3 -m pip install aiohttp aiortc Pillow
```

将 [closet.py](closet.py) 的 `ORIGIN` 改成网站实际的 HTTPS 源，只含协议、主机和必要的端口。为 `/mc`、`/mc/` 和 `/mc/download` 配置反向代理，目标为 `127.0.0.1:25567`。保留查询参数、Origin、POST、Cookie 和 WebSocket 升级请求。授权响应禁止缓存。使用一个网页服务进程保存内存会话。

在游戏根目录分别启动以下服务，每条命令使用独立终端或进程管理器。

```sh
python3 invite_gate.py serve
(cd mc-web && python3 mc_web.py)
```

**先绑定服主，再发邀请。** 服主本人先私下完成设备绑定并核对昵称和 UUID。为该身份配置游戏 OP，确认换机保护生效后，在网页服务和游戏进程的私有环境中设置 `FRIENDSMC_OWNER`，值为区分大小写的已绑定昵称。启动这些进程时加载配置。未设置时，网页管理入口关闭。最后再向其他成员发放各自的邀请码。

### 3. 配置线路并编译客户端

| 配置 | 要修改的位置 |
| --- | --- |
| HTTPS / WSS | 在 `MinecraftConnect.cs`、`AutoUpdate.cs`、`ModCatalog.cs`、`TailTest.cs` 和 `closet.py` 中统一替换 `mc.example.com`。网站源与工具里的授权地址要一致 |
| 可选 TCP | 在 `MinecraftConnect.cs` 和 `ops/keeper.py` 设置三条隧道的示例主机和端口。在 `TailTest.cs` 和 `ops/keeper.py` 将 `REPLACE_WITH_CERTIFICATE_SHA256` 替换为叶证书的 SHA-256 指纹 |
| 可选 SSH | 在 `DirectTransport.cs` 设置主机、端口、受限转发账号和经核实的 SSH 主机公钥，同时更新 `MinecraftConnect.cs` 的显示文本。保留占位值会跳过这一路径 |

启用 TCP 时，在 `mc-tailnet` 目录放置 `tls.crt` 和 `tls.key`，限制私钥权限。从游戏根目录计算指纹，再单独启动 TLS 服务。各 TCP 隧道均指向 `127.0.0.1:25568`。证书轮换时要同步分发新指纹。

```sh
openssl x509 -in mc-tailnet/tls.crt -noout -fingerprint -sha256 | cut -d= -f2 | tr -d ':'
(cd mc-mefrp && python3 mefrp_gate.py)
```

启用 SSH 时，使用专属账号，只允许转发到 `127.0.0.1:25565`，关闭交互式会话、远程转发和其他目的地址。[公钥查询脚本](ssh_authorized_key.py) 由管理员持有，以游戏服务用户运行，从其主目录下的数据库查询活跃设备。登录账号与公钥查询脚本的执行用户承担不同职责。

在有 .NET Framework 4.x 编译器的 64 位 Windows 上，从仓库根目录运行 [build.ps1](build.ps1)，输出到新目录。

```powershell
.\build.ps1 -OutputDirectory .\build\local
```

将生成的 `MinecraftConnect.exe` 放到游戏根目录。基础构建不启用签名更新和模组自动补装。公开源码使用已有的本地 PCL2，不含第三方启动器、补丁、游戏文件和实际发布密钥。

### 4. 可选的签名更新和模组清单

在受信任的 Windows 发布账户上运行。首次使用 [New-UpdateKey.ps1](New-UpdateKey.ps1) 创建 RSA 密钥，私钥保存在该用户的密钥容器中，脚本仅导出公钥。后续发布沿用同一密钥，为工具递增四段版本号，为模组递增修订号，每次使用新的输出目录。

```powershell
.\New-UpdateKey.ps1 -OutputDirectory .\local\keys
$pub = '.\local\keys\UpdatePublic.xml'
.\Build-ModRelease.ps1 -Revision 1 -Pack .\local\FriendsMC-26.4-Xaero.mrpack -ModArchive .\local\mods.zip -PublicKey $pub -OutputDirectory .\build\mods1
.\Build-Release.ps1 -Version 1.7.0.0 -PublicKey $pub -Catalog .\build\mods1\clientmods.manifest -OutputDirectory .\build\release1
```

- 模组构建还需 Python。[client_pack.py](client_pack.py) 规定了包名 `FriendsMC 26.4 Xaero`、加载器版本、禁用传送的 Xaero 配置和 Modrinth 下载来源。ZIP 需包含与索引逐一匹配的 `mods/*.jar`。脚本校验文件散列和模组 ID。
- 只提供工具更新时，可跳过模组构建并省略 `-Catalog`。将客户端放在游戏根目录，对应的 `release.manifest` 和启用时的 `clientmods.manifest` 放在 `mc-web/`。先部署匹配的可执行文件，再发布清单。
- [AutoUpdate.cs](AutoUpdate.cs) 验证清单签名和程序摘要。[ModCatalog.cs](ModCatalog.cs) 验证模组清单。首次安装包应通过可信渠道提供给玩家。

### 5. 可选的衣柜、地图和服况

**皮肤**　服主需在服务端为 SkinRestorer 配置名为 `wardrobe` 的提供方。将其名称和档案查询指向网页进程的两个本机接口 `/minecraft/profile/lookup/name/{key}` 与 `/session/minecraft/profile/{key}`。应用皮肤时会通过控制台调用 `skin set wardrobe`。可将自己有权使用的宽臂和细臂 PNG 分别放在 `mc-web/defaults/15.png`、`mc-web/defaults/0.png`，未提供时仍可上传自定义皮肤。

**服况和地图**　将 `ops/` 放到游戏根目录。在已启动过一次的同版本 Fabric 隔离实例中，运行 `python3 ops/build_pulse.py ./java25/bin/java /path/to/ecj.jar`。ECJ 需要支持 Java 25。将生成的 `ops/friendsmc-pulse-1.0.0.jar` 放入服务端 `mods/`，在维护窗口启用。它负责报告刻耗时、区块耗时和在线状态，并处理限定的权限操作。[地图进程](ops/cartography.py) 从已保存的主世界区块生成地图缓存。按本服设置调整 [community.js](community.js) 的出生点示例。

**进程管理**　启用 [keeper.py](ops/keeper.py) 前，确认世界、控制台管道和日志均已存在，并核对 JVM 参数和工作目录。它能启动游戏进程，不能同时启用第二套自动拉起游戏的服务。Supervisor 示例见 [游戏守护](ops/friendsmc-keeper.conf) 和 [地图](ops/friendsmc-map.conf)。为守护进程配置与网站相同的服主环境变量，确保它启动的 Java 进程也能读取。

## 验收与排障

用普通测试账号按顺序验收。每一步都能缩小故障范围。

1. 在 `/mc` 下载工具并首次绑定。检查工具是否显示「已验证」，游戏白名单里是否出现对应昵称。
2. 按 **C** 复制地址，添加到游戏的多人列表。检查版本和人数，再实际进服、退出，核对服务端的加入和离开日志。
3. 在隔离环境分别验证指定线路可用、部分隧道中断、所有隧道不可用时的连接。确认 WSS 回退仍要求绑定设备，再验证进服和退出。
4. 用同一 Windows 用户重新打开工具，确认重复启动显示相同地址。关闭工具后占用本机默认端口，再启动，确认复制结果包含新的端口。
5. 按 **K** 确认进入衣柜，地图加载后标题仍在视口顶部。再从手册点授权，确认原标签页保留在手册，普通账号无法进入服主管理。

[浏览器回归测试](tests/closet_landing.py) 需要 Chrome 和 Python 的 `websockets` 包，运行 `python tests/closet_landing.py` 检查延迟加载、窄屏、手动滚动与过期入口。[授权测试](tests/tab_auth_smoke.py) 使用网页服务的 Python 依赖，运行 `python3 tests/tab_auth_smoke.py` 在临时数据库中验证配对、重放、撤销白名单、授权过期和权限隔离。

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
