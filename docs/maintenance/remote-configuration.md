# 可扩展远程配置通道与开屏素材同步

日期：2026-12-13。对象：`D:/img/Canvas` 主源码及 `D:/img/cloudflare/cf-admin` 官网源。

## 1. 目标与边界

建立客户端长期可扩展的远程配置通道。开屏图片是第一个消费者，不是通道本身。官网只保存、下发 JSON 配置，不上传或代理图片；GitHub Releases 存放公开原图，客户端下载并缓存。新图库仓库为 `Booyong/YongMuImg`：通过专用 API 凭据上传 Release 资产，索引文件通过 GitHub API 明确指定 Booyong 作者与提交者，不推送本机 Git 历史。原子目录与原文件名保留在 catalog 的逻辑路径与浏览索引中，Release 资产平铺；GitHub 会把资产名的空格规范化为点号，下载 URL 使用实际 `asset_name`，不修改本地原图或原文件名。不得把图库管理、账号验证、版本升级、可执行代码热更新与此通道耦合。

客户端源码、官网接口与独立后台模块分别交付；不自动升版、安装、提交或推送客户端。官网接口已上线，默认关闭在线开屏；上传图库不等于发布配置，现有本地素材保持可用。

远程配置只能调整客户端已支持的能力，不能凭空增加原生功能。未来模块通过实现处理器接口并注册到 DI 扩展；未知模块忽略，单个模块失败不阻塞其他模块。

## 2. 分层与依赖方向

```text
官网公开 HTTPS 配置入口（固定自有域名）
                 ↓ JSON，最大 64 KiB
RemoteConfigurationService：传输、协议校验、轮询、模块分发
                 ↓ IRemoteConfigurationHandler
SplashAssetSynchronizer：素材清单校验、按哈希增量下载
                 ↓
SplashAssetCache：文件完整性、快照原子提交、本地候选路径
                 ↓ 只读本地
StartupSplashImageResolver：在线缓存 → data/splash → SOM.png
```

通用传输层不知道图片格式；开屏处理器不知道官网数据库；UI 不请求网络。下载与配置传输的 HttpClient 分开：配置只访问固定可信入口，图片只访问清单明确列出的 HTTPS 地址。图片客户端不自动跟随重定向，由下载器逐跳检查 HTTPS，最多 5 次；不携带登录令牌或 GitHub 凭据。

`App` 拥有生命周期和取消令牌；`MainWindow_ContentRendered` 首次触发后台循环，不等待下载。退出只取消任务，不阻塞退出。使用独立 `SemaphoreSlim` 避免同实例并发同步；不同实例的文件操作使用唯一临时文件和原子覆盖，不暴露半文件。

## 3. 入口与服务端

- 客户端内置两个入口：`https://yongmu.com.cn/api/client/runtime-config`、`https://019890311.xyz/api/client/runtime-config`。主通道失败尝试备用通道；两者都必须部署相同协议。只接受 HTTPS、标准端口、精确主机及固定路径，不跟随配置入口重定向。不把 GitHub 仓库、Release 标签、图片名或加速域名固定在程序里。
- 官网公开 `GET /api/client/runtime-config`：不要求登录，不收集硬件标识，只返回公开配置。
- 官网管理员 `POST /api/admin/runtime-config`：复用现有 Bearer 管理员会话，`action=get|set`。后台左侧有独立的「下发通道」模块，不与「运营配置」或图库管理混用。
- 后台入口：`https://yongmu.com.cn/Sxisng820-8382-xid.html#remote-config`（备用域名同路径）。页面接入 `public/modules/remote-config.js` 与独立样式；只调用同源管理员接口，令牌不附加到外部地址。
- 现有管理员后台域名 `https://wx.019890311.xyz` 同样使用此模块，已明确加入配置写入 Origin 白名单；不使用泛子域规则。来源拒绝返回 403/ORIGIN_DENIED，真正缺失或失效的会话返回 401/SESSION_REQUIRED，页面提供重新登录入口，不把所有 403 当作登录过期。
- 使用独立 `app_settings.key=client_remote_config`，不修改已有 `runtime_settings`，避免旧配置页面保存时丢掉新模块。
- Supabase 是配置唯一写入源；D1 只镜像备份。不允许把 Supabase 读取故障当作“关闭在线素材”的有效配置，应返回错误，客户端保留已有快照。未配置记录才返回默认关闭状态。
- 配置读写均限制大小、版本和模块数量。图片由客户端访问 GitHub/加速线路，官网不消耗图片存储或传输流量。

## 4. 协议 v1

```json
{
  "schema_version": 1,
  "revision": "20261213-1",
  "check_interval_hours": 6,
  "modules": {
    "splash": {
      "enabled": true,
      "images": [
        {
          "id": "welcome",
          "sha256": "SHA256",
          "size": 123456,
          "extension": ".png",
          "urls": [
            "https://ACCELERATOR/https://github.com/OWNER/REPO/releases/download/ASSET_TAG/IMAGE.png",
            "https://github.com/OWNER/REPO/releases/download/ASSET_TAG/IMAGE.png"
          ],
          "start_at": null,
          "end_at": null
        }
      ]
    }
  }
}
```

`SHA256/ACCELERATOR/OWNER/REPO/ASSET_TAG/IMAGE` 是填写槽，不是可直接发布的值。哈希必须为 64 位十六进制，size 是文件字节数。时间使用带时区的 ISO 8601，内部按 UTC 比较；可省略时间。图片建议采用当前窗口 948:415 的构图，保留经文与底栏安全区；不改开屏布局。

协议约束：

- `schema_version` 必须为 1；`revision` 非空且最长 128 字符，用于追踪，不作为单调升级门禁。回退发布旧素材用新 revision，内容去重依据哈希。
- 轮询 1–168 小时，默认 6 小时；每次主界面就绪立即尝试一次，随后低频检查。请求失败保留缓存。
- `modules` 最多 32 个；未知模块保留为 JSON、客户端忽略，已知模块自行验证。
- 开屏最多 32 张，每张最多 8 MiB，总计最多 128 MiB，每张最多 4 个 HTTPS 下载地址。
- 第一版接受 PNG/JPEG/WEBP/BMP。图片解码前检查尺寸，最长边不超过 8192、总像素不超过 32M，随后完整解码验证。
- 拒绝重复 id、无效哈希、非法时间、非 HTTPS 地址、用户信息 URL；远程 id 不参与磁盘路径构造。
- 传输和下载均有超时、取消、实际流量上限；不能只依赖 Content-Length。清单从自有 HTTPS 获取，哈希不接受加速站提供的替代值。
- `enabled=false` 或有效清单无当前图片：回到本地默认素材，不关闭启动窗口。

## 5. 本地缓存与状态转换

缓存根：`%LOCALAPPDATA%/CanvasCast/RemoteConfiguration/splash`。

```text
splash/
  assets/<sha256>.<extension>   按内容寻址，不覆盖用户 data/splash
  current.json                最后一次完整提交的开屏快照
  *.tmp                       唯一临时文件，finally 清理
```

状态：

```text
当前完整快照
  → 收到并验证新清单
  → 对已存在文件核对大小、哈希及解码；复用合格文件
  → 缺失素材逐个下载，备用线路仅在前一条失败时尝试
  → 所有未过期素材准备成功
  → 原子替换 current.json
  → 下次启动读取新候选列表
```

任何下载、校验、取消、磁盘错误均不得替换快照。写入中断最多留下不被快照引用的资源，不会出现半图库。未来生效图片提前缓存；已过期图片不下载、不展示。相同内容不重复下载，不因 revision 相同而跳过文件完整性检查。

本次开屏只在窗口构造时选图，后台不会更新正在显示的图片。新快照即使本次运行期间提交，也只影响下一次构造开屏。离线仍使用未过期的完整快照；过期素材不重新展示，继续本地回退。

首期不自动清理历史资源，以确保不误删其他实例正在使用的文件或用户数据。素材写入使用跨进程独占锁，素材目录限制 512 MiB / 2048 文件，达到上限停止新写入并保留当前快照。后续垃圾回收需单独设计跨实例锁和保留策略，不能混入 UI 随机选择逻辑。每张图片先检查哈希缓存；缺失时尝试复用程序 `data/splash` 和 `generated-images` 中内容一致的本地图，再请求网络。扫描只在后台进行，忽略重解析目录，最多 4096 条候选；复用时复制到专用哈希缓存，不改原图，不因同名文件存在就跳过完整性校验。

启动选图只检查快照、有效期、文件大小和图片头尺寸，不完整解码整个池；实际选中的图片通过现有 Skia/WPF 入口解码，返回 null 时继续下一张。后台同步才对缓存进行完整哈希与解码检查。

## 6. 源码入口与扩展方式

| 入口 | 职责 |
|---|---|
| `Services/RemoteConfiguration/IRemoteConfigurationHandler.cs` | 模块契约 |
| `Services/RemoteConfiguration/RemoteConfigurationService.cs` | 通道与生命周期循环 |
| `Services/RemoteConfiguration/SplashAssetSynchronizer.cs` | 图片模块与下载 |
| `Services/RemoteConfiguration/SplashAssetCache.cs` | 清单、图片完整性、快照 |
| `Core/ServiceCollectionExtensions.cs` | 注册通道及处理器 |
| `UI/MainWindow.StartupDiagnostics.cs`、`App.xaml.cs` | 主界面就绪启动、退出取消 |
| `UI/StartupSplashImageResolver.cs` | 本地缓存优先及旧素材回退 |
| 官网 `functions/_utils/remote-config.js` | 通用配置读写与协议检查 |
| 官网 `functions/api/client/runtime-config.js` | 公开只读入口 |
| 官网 `functions/api/admin/runtime-config.js` | 认证配置写入入口 |
| 官网 `public/modules/remote-config.js`、`remote-config.css` | 独立后台配置草稿、导入、读取与下发 |
| 官网 `functions/_utils/delivery-policies.js` | 全图库校验、策略存储、规则组合与每次检查动态抽取 |
| 官网 `public/modules/delivery-policies.js` | 新建/编辑策略、规则组合、启用与保存，不要求手写 JSON |

新增模块时：定义独立配置结构 → 实现 `IRemoteConfigurationHandler` → 注册 DI → 在 `modules` 下发布该模块。不要在通道中增加 splash/notice 等分支，也不要把可执行脚本、DLL 或命令作为配置解释执行。

## 7. 发布配置操作

1. 在 GitHub 独立公开素材仓库/Release 上传带版本的图片，不反复覆盖同名内容。
2. 本地计算真实 SHA-256 和字节数，填写原始地址及可选加速地址。
3. 登录官网后台，左侧选择「下发通道」。正常使用顶部抽取策略：读取全图库 → 新建策略或点击「全图库随机 10 幅」 → 配置范围、数量、方式与检查间隔 →「保存并启用策略」。不要求手写 JSON。旧固定 19 张开屏预设保留在「固定图片配置（兼容）」中，只有停用策略才用于开屏。
4. 核对后点击「保存并下发」。页面通过现有会话提交完整配置；配置变化会自动递增 revision，保存失败保留草稿。保存前重读防止覆盖已观察到的其他管理员更新，但该检查不是服务端原子并发锁。再读取公开接口确认 revision 和清单，公开响应最多缓存 60 秒。
5. 在已具备此机制的客户端运行期间完成下载；下一次启动验收新图。程序没有运行时不会自动下载，不增加常驻服务。
6. 撤回时发布 `enabled=false`，或发布引用旧图片的新清单。不删除源图片，不改变增量更新包排除 `data/splash` 的约定。

## 8. 验证与验收边界

- 主工程构建；保持 DPI、unsafe、单实例、版本字段与正式资源打包工具不变。
- 主源码的确定性 HTTP 测试：正常同步、备用地址、哈希错误、坏图、大小上限、未知模块、无效协议、离线、停用、时间范围、增量复用、取消及快照不被失败覆盖。
- 官网直接调用处理器：未配置默认值、读失败不冒充停用、协议校验、认证写入边界、JSON 响应和大小上限。
- 独立回滚副本恢复原始源码哈希，并以相同输入重跑基线命令。回滚副本不是另一套开发环境，不在其上构建整套程序。
- 构建/模拟 HTTP 不等于已安装程序视觉验收，也不等于真实 GitHub 加速线路、生产接口、网络速度验证。生产验收需用户选定图片、完成网站部署与客户端发布后进行。

## 9. 安全边界

- 此 API 下发公开、非敏感配置。允许匿名读不是越权；管理员配置写入必须使用现有管理员会话，客户端没有写入接口能力，也不持有管理员密码、服务角色密钥或 GitHub PAT。
- 数据库 key、表和 SQL 固定，不接受客户端指定表名、文件路径或管理员动作。协议只解释数据，不执行脚本、命令、DLL、网页或反射类型名。
- 所有 URL 禁止用户信息、片段、非标准端口；下载连接在实际 DNS 建连时拒绝内网、回环、链路本地及保留地址，避免恶意配置探测用户内网。每次图片跳转重新检查 HTTPS 和实际目标，限制次数。
- 配置与图片大小、数量、时间、哈希、图片像素均有上限；临时文件名随机、资源名按哈希生成，防止路径穿越和超量写入。公开接口错误不回显数据库异常、凭据或内部信息。
- TLS 使用系统默认证书验证，不关闭验证，不伪造浏览器身份，不依赖可逆的客户端共享密钥。两个域名需要有效证书、受控 DNS 和同一权威配置。域名控制权丢失或服务端入侵不在 HTTPS 本身的防护范围内。
- 本轮不宣称绝对防渗透。上线时应启用 Cloudflare WAF/速率限制、管理员强认证及最小权限；如果威胁模型包含配置服务器被攻陷，后续增加离线私钥签名/内置公钥验签及密钥轮换，不用把私钥或共享管理密钥塞进客户端代替签名。

## 10. 全图库动态抽取策略

- 图库来源由官网策略配置引用公开 GitHub `catalog.json`；客户端既不读取全图库，也不持有仓库写入凭据。只缓存图库元数据 60 秒，最多 1 MiB / 4096 路径。当前图库含 185 路径、184 份不同内容。
- 策略保存在独立 `app_settings.key=client_delivery_policies`，不会被旧运营配置或固定图片保存覆盖。最多 16 个命名策略，选定一个启用；每个策略可组合最多 8 条规则，清单总计最多 32 幅。新增一种规则只改网站生成器，不向客户端下发执行代码。
- 规则可选择全图库、原开屏、生成图片、生成根目录、圣经主题，并叠加排除范围。每次随机使用服务端密码学随机打乱；按时间轮换按时段从排序池选取。组合先为较小候选池预留图片，最终按规则原顺序拼接，按 SHA-256 去重。前后两次随机允许重合，不是强制完全换新。
- `GET /api/client/runtime-config` 在客户端启动检查和运行期间轮询时读取已启用策略，生成新的协议 v1 清单（默认示例为全图库随机 10 幅）；响应 `Cache-Control: no-store`，不能被 CDN 作为所有客户共用的固定随机结果。无需设备标识。没有启用策略时保留原固定配置；模块分发协议不变，其他模块原样保留。
- “推送”实质为客户端主动检查：程序运行期间先下载缺失图片，全批成功后原子提交快照，下次开屏使用；不会在程序未运行时常驻下载，也不等待网络后才展示本次开屏。已有有效哈希缓存跳过、存在有效本地图则复用、只补下载缺少或损坏图片。
- 保存时校验各策略候选数和配额；实际读取时图库失败、可用图片不足、字段无效或下载不完整不能伪装成停用。服务端返回错误，客户端保留上一份完整快照。新图片加入 GitHub 清单后，后续元数据刷新可纳入抽取，无需在客户程序写死图片名。
- 验证输入示例：清单 10 幅、缓存已有 3 幅、本地图有 2 幅，修改态只请求剩余 5 幅；重复清单新增请求 0；下一批 7 幅已缓存、3 幅新图时仅请求 3 幅。仍需区分模拟协议验证与已安装程序真实网络/视觉验收。

## 11. 开屏下载策略（2026-12-17 主源码）

服务端决定地址与顺序、线路完整下载时限、响应头等待时限、正文无进度时限、单图/整批预算及失败处理。客户端不测速重排、不额外补源；序号使用实际循环位置，线路日志以原始地址主机作诊断标识，不用序号标识线路身份。

`modules.splash.download_policy` 为可选的版本化对象，示例：

```json
{
  "version": 1,
  "source_timeout_seconds": 120,
  "headers_timeout_seconds": 30,
  "idle_timeout_seconds": 30,
  "image_timeout_seconds": 300,
  "batch_timeout_seconds": 900,
  "max_retries": 0,
  "retry_delay_seconds": 0,
  "failure_mode": "next_source"
}
```

- 官网沿用 `client_remote_config` 配置读写与现有模块 JSON 编辑入口，保存此对象即可调参；动态抽图后仍合入已保存的下载策略，不会被图库生成器覆盖。没有保存策略时，公开接口下发上述服务端默认值。未新增专用可视化调参控件。
- 线路完整预算覆盖连接、响应头、重定向和正文；响应头计时每次请求独立，正文收到字节后重置无进度计时。单图预算覆盖该图所有线路、重试和间隔；整批预算从取得同步锁开始，到快照提交前检查，不能靠切线路或重试无限续期。同步本地文件操作不能被强制抢占，操作完成后再次检查预算，过期不提交新快照。
- `max_retries` 是每条线路的额外尝试次数。仅传输错误、超时、HTTP 408/429/5xx允许重试；其他 HTTP 错误、大小/哈希/解码失败不在同线路重试。`next_source` 在重试耗尽后切下一地址，`stop` 停止本批并保留上一快照。用户取消始终优先，不得伪装成线路超时。
- 安全上限：线路 1～600 秒、响应头/无进度 1～120 秒、单图 1～1800 秒、整批 1～7200 秒、额外重试 0～3 次、间隔 0～30 秒。各预算独立，最先到期者生效；非法字段或未知策略版本/模式拒绝，不静默降级。HTTPS、公网实际建连、重定向上限、图片大小与哈希/解码检查、整批原子生效不受远程开关控制。
- 旧客户端保留原 `urls` 格式及每图最多 4 个地址，忽略新增字段但不会获得新策略执行能力。新客户端收到完全缺失的策略时使用兼容值：线路 120 秒、响应头 30 秒、无进度 120 秒、单图 480 秒、整批 7200 秒、不重试、失败切下一源。显式 null 或不完整/非法策略不得冒充旧配置。
- 本节描述主源码及官网源的实现，不代表官网已部署、客户端已发布或真实线路/下次开屏已验收。未来提高地址数量或增加新的执行模式需要先升级客户端协议，不能只调整服务端。

## 在线歌谱加密线路（2026-12-19）

- 复用现有下发通道，新增 OnlineScoreRouteConfiguration 处理器及 modules.online_scores。管理员仍使用既有模块 JSON/导入入口；服务端和管理端共用字段校验，不另建配置仓库或图片代理。
- 管理态字段：version=1、enabled、带时区的 expires_at、refresh_minutes（5～1440），以及 api_routes、download_routes。每类最多 32 条；每条包含 HTTPS 域名 base_url（端口和 API 前缀）、priority（0～100）、ips（最多 8 个公共 IPv4/IPv6 地址）。启用时至少一条 API。私有、回环、保留及 Fake-IP 地址不能作为备用 IP；有效期最长 31 天。
- 每次请求客户端生成临时 ECDH P-256 密钥，以 X-Canvas-Route-Key 发送 SPKI 公钥；服务端生成临时密钥，以 ECDH 共享秘密的 SHA-256 派生 AES-256-GCM 密钥，随机 12 字节 nonce、16 字节认证标签，关联数据为 online_scores:v1。请求结束释放临时密钥，客户端不写死共享解密密钥。
- 服务端先对原始线路 JSON 做 ECDSA P-256/SHA-256 签名，再加密签名封装。线上的模块只含 version、cipher=ECDH-P256+A256GCM、server_key、nonce、payload、tag，不含明文域名/IP。客户端解密后用内置 SPKI 公钥验签；没有协商公钥的旧客户端不收到该模块，不能降级为明文。加密后整个配置仍限 64 KiB。
- 签名私钥只配置在官网 Secret ONLINE_SCORE_ROUTES_SIGNING_KEY（PKCS#8 PEM），不进入源码、公开 JSON、管理员导入草稿或日志。首次启用须使用与客户端公钥匹配的私钥；轮换签名信任根仍需先更新客户端。
- 客户端验证签名、版本、时间和全部线路后才原子替换快照。缓存使用当前 Windows 用户 DPAPI，重启重新解密、验签；坏配置保留尚未过期的旧快照，过期使用内置官方入口。失败刷新每分钟最多一次。
- 搜索、歌词、歌本索引、节点发现统一选线，按本机完整 HTTP ping 耗时排序，5 分钟后重测；只对传输故障、超时和 500/502/503/504 换线。权限/业务拒绝、403、429 不换线规避；换线重新生成认证头，保留参数/正文。
- 设备登记使用配置 API 前缀，传输失败尝试备用 API；不改变安装标识，不因业务拒绝重新登记。下载候选合入配置线路，配置变化清除旧候选；可撤销线路不写入旧官方节点持久化目录。下载全部失败后限频刷新，后续重试使用新清单。
- 备用 IP 只替换 TCP 建连地址，URL 域名、HTTP Host、TLS SNI 和正常证书校验不变；不使用裸 IP URL，不跳过 TLS。系统代理/TUN 地址不得当作官方 IP 写入清单。加密保护下发和缓存，不代表客户端运行时无法读取其需要使用的公开线路。
- 首次接入需要升级客户端；兼容协议下的域名/IP/端口/API 前缀及线路增减可由官网调整。认证算法、参数或返回结构变化仍可能需要客户端更新。此处是源码实现，不表示官网已部署、Secret 已配置或客户端已发布。

## 全部业务下发统一加密（2026-12-20）

- 通用配置使用 X-Canvas-Delivery-Key 独立临时公钥，ECDH P-256 / SHA-256 / AES-256-GCM 加密整个配置对象；未知或未来 modules 也被整体覆盖。在线歌谱模块仍独立验签、解密，不再使其他模块暴露为普通 JSON。开屏新缓存使用 DPAPI，兼容读取并迁移已有 current.json，不删除旧资料。
- 公告/运营提示在 verify、heartbeat 的 auth 响应中整体加密。版本策略、更新包清单、升级计划及回退选项统一使用 update 响应加密。客户端先验签并检查用途和 10 分钟有效期，再交给原业务解析；支持相同目的的官网兼容版本接口。数据主体仍按既有业务规则验证，不因解密成功跳过安装包完整性或许可校验。
- 认证关联数据绑定 canvas_delivery:v1:runtime_config、auth、update，跨用途/跨会话密文不能互换；签名使用同一服务器信任根。协商后的成功响应必须是密文，不能降级接受明文业务配置。外层密文限 256 KiB，解密后的正文限 64 KiB。
- 无新公钥的旧客户端：通用模块返回空清单；基础账号验证保持原协议，但不返回公告和支付业务提示；更新接口只返回原更新入口/官网的升级引导，不下发明文线路或计划。旧客户端不能获得新的加密业务能力；公开的状态码、版本引导、软件包和客户日志本身不是保密内容。
- 官网和 Supabase 的相关处理器必须一起部署，并在两处设置 ONLINE_SCORE_ROUTES_SIGNING_KEY。新增协议不会加密客户端发出的原业务请求或公开软件文件；HTTPS、基础授权、设备标识及签名信任根的边界保持不变。

返回：[模块维护索引](README.md) · [文档总索引](../README.md)

## 客户端通知

### 代码策略管理与未登录投递（服务端已上线，客户端待发布）

后台侧栏新增独立“通知管理”，public/modules/client-notice-editor.js 管理列表与单条编辑：新建通知 → 粘贴 AI 生成的 HTML/CSS/内联 JavaScript → 设置消息等级、有效期、立即/定时发送 → 预览 → 保存 → 发送。名称和备用正文由 noticeCodeDraft 提取，不再手填模板、主题色、优先级、频率或原生按钮；有效期留空为长期有效。旧通知的四模板、Markdown与原生按钮仍保留兼容，旧发布和历史接口保留。

noticePolicyDraft 校验代码、UTF-8 24KiB预算和截止/发送时间。新草稿存 notice_policies，保存不创建投递记录。manage_notice_policy 锁定策略，在同一事务中创建 notices 并保存关联；重复发送复用同一notice_key，相同保存重试返回当前版本，版本冲突提示重新加载。发送后内容只读，修改须新建通知。停用/删除停止下发，删除联动通知与设备回执；策略列表核对真实notices启用状态，兼容旧历史界面的停用/删除操作。

定时发送将 send_at 写入 content.starts_at，投递端按服务器时间筛选，到时开始下发；不依赖后台网页保持打开，也无需新增cron。status 保存事务状态，policyState 和真实通知启用状态派生列表的未发送/待定时发送/已发送/已过期/已停用。客户端启动检查、运行期间每分钟检查，断网后仅在有效期内补收。默认每台设备一次。普通消息只进入消息列表并提示头像红点；紧急消息生效后直接弹出，不因投影、播放、编辑或主窗口失焦延后。

新策略 content.audience=all；/api/client/notices 不要求账号登录，只返回此公开受众，旧 account 内容不从此接口下发。主客户端 PublicNoticeService 使用固定主/备用官网接口，ClientDeliveryExchange(notices) 协商加密并验证服务端签名。随机设备UUID、已展示/稍后提醒状态与待回执存 %LOCALAPPDATA%/CanvasCast/Notices/device-state.json，不使用用户名、登录令牌或硬件指纹。真实展示才写shown，稍后提醒一小时；网络失败保留回执并在下次检查重试。notice_device_events/notice_device_receipts 与账号回执分离，统计明确显示设备数而非账号数。

JS noticeHtmlDocument 与 C# NoticeContentRenderer.HtmlDocument 同步处理完整HTML和片段：完整文档在原head前插入策略，不重复套html/body、不覆盖作者body样式；片段使用同一默认包装。客户端沿用WebView2，宿主对象/消息桥、下载、权限、脚本对话框保持关闭；内联交互可用，HTTPS链接交浏览器。旧图片路径保留大小/超时检查和备用内容。

调用：ClientNoticeEditor.save → notice-policies(save) → noticePolicyDraft → manage_notice_policy；send/schedule → 同一RPC → notices → D1尽力镜像。PublicNoticeService.Start → RunAsync/PollAsync → api/client/notices → pendingDeviceNotices/recordDeviceEvents → ClientDeliveryExchange(notices) → NoticesReceived → MainWindow.Dispatcher → ShowAuthServiceClientNotices → 原通知队列 → NoticePagerWindow/NoticeHtmlView。ReportAsync → 本地状态/事件队列 → 下次PollAsync → record_notice_device_event，重复event_id幂等，received不写展示回执。

UI以 IsPublic 分隔两条链路，公开active_notice_keys只清公开待显与历史；账号ActiveNoticeKeys不是已展示历史的完整清单。ClearAccountClientNotices 仅清账号项，登录/退出保留公开通知。用户菜单未登录时也可查看公开通知，WithUserCenterReadState 保留IsPublic并从shown更新单一未读集合。关闭主窗口取消设备轮询、释放HTTP和窗口，迟到结果不再入队。

本轮直接修改 D:/img/Canvas 与官网唯一源 D:/img/cloudflare/cf-admin，迁移 20270103030000_notice_policies.sql 已应用到 Supabase yongmu（数据库登记版本20270102123545，name=notice_policies）；官网生产部署2065f3f8已生效，未向真实客户端发送通知。旧 app_settings.client_notice_draft 保留，新界面每条策略独立保存。?notice-preview=1 复用编辑区，保存/发送/刷新禁用，不使用管理员凭据。

验证：内存PostgreSQL上36项代码/事务/定时边界/幂等/设备去重/停用删除、18项接口/匿名下发/加密验签/无效参数检查通过；官网已有全量357项通过。后台内联脚本/模块语法/独立入口核对通过；真实浏览器核对完整HTML、内联按钮、定时字段、460px换行与只读禁用。主工程Rebuild通过（0错误、2条既有WFAC010警告），主程序集设备状态12项及HTML包装5项通过，涵盖未登录默认态、开始/到期门控、重启去重、离线回执、稍后提醒及释放。运行中的CanvasCast占用标准输出，最终验证输出放系统临时目录；未关闭用户程序，也未改安装版本。生产迁移/部署、真实未登录客户端端到端、多DPI/投影设备未验收。

### 生产部署与在线验证

官网唯一源 D:/img/cloudflare/cf-admin，执行 npx --no-install wrangler pages deploy public --project-name auth-cf --branch master --commit-dirty=true。正式部署2065f3f8-985b-4935-8625-9399d1568cee，部署地址 [Pages](https://2065f3f8.auth-cf.pages.dev)，Cloudflare canonical_deployment/production/deploy success 已核对。仅部署网站与通知数据库，不升版、安装或发布桌面程序，不创建测试通知。

迁移内容仍来自 supabase/migrations/20270103030000_notice_policies.sql，Supabase MCP登记为20270102123545_notice_policies；以后续部署按登记name与实际表检查，避免重复建表。新增notice_policies、notice_device_events、notice_device_receipts和3个RPC已核对，RLS启用，anon无读权限、service_role有权限；用户33/许可33/设备30部署前后数量一致，通知/策略/设备事件/回执均为0。已有ADMIN_KEY、SUPABASE_URL、SUPABASE_SERVICE_ROLE_KEY与ONLINE_SCORE_ROUTES_SIGNING_KEY保持，未回显密钥。

正式域名 yongmu.com.cn、019890311.xyz、wx.019890311.xyz 共39项在线检查通过：后台200、通知编辑器/内容模块与主源逐字节一致、未认证管理接口403；未登录设备POST /api/client/notices为200，ECDH/AES-GCM解密和客户端内置ECDSA公钥验签通过，用途notices与有效期正确，通知列表为空。已登录Chrome新标签读取正式后台列表成功，“新建通知”可打开代码/普通紧急/有效期/立即定时字段；紧急与定时选择动态显示发送时间。未点击保存或发送，原有用户后台标签未修改。

部署恢复入口：上一正式部署732e4f66-d038-46a7-83ab-f44168a172cf保留，可用Cloudflare Pages回滚网站；新表/RPC是增量迁移，回滚网站时保留数据库和后续业务数据，不删表。客户端头像红点/无外框/紧急打扰属于主源码新功能，仍需新版桌面交付才在客户程序生效；不把服务端上线视为客户端已更新。当前不增建发布目录/源码副本或部署报告，知识原位更新。

### 消息等级、头像红点与无外框窗口（本轮源码）

content.level 是统一等级来源，值为 normal/urgent，缺失或未知值按普通展示。noticePolicyDraft 校验操作者选择，normalizeNoticeContent/noticePayload/packNoticePayloads 保留等级，保存与立即/定时发送沿用现有content_json，无新增数据库列。后台增加“消息等级”选择与列表等级列，草稿加载保留等级、等级修改计入未保存状态，发送后只读；编辑器与内容模块资源版本同步更新，避免旧缓存丢失等级。

ClientNoticeContent.IsUrgent → ClientNoticeDisplayItem.ShouldInterrupt → MainWindow.TryDisplayClientNotice。普通消息不走自动弹窗、不抢焦点；仍入同一历史集合，UserCenterSnapshot.UnreadCount → UserCenterView.UpdateSnapshot → AvatarUnreadDot。未读大于0才显示头像右上红点，无数字气泡；账号菜单“消息”打开独立列表。打开头像或列表不修改已读；详情实际加载、窗口已载入/可见且未最小化后 MarkDisplayed → shown → WithUserCenterReadState → _readClientNoticeKeys，同步头像/列表。还有未读时保留红点，全部已读或消息失效后消失。

紧急消息校验starts_at、expires_at、设备/账号频控与稍后提醒后，直接显示激活的Topmost无外框窗口；不要求主窗口前台，也不等待投影、播放、编辑、其他拥有窗口。窗口不绑定Owner，避免主窗口最小化连带隐藏；不修改投影或播放状态。一条紧急详情显示时其他紧急消息排队；紧急消息可打断普通详情。主动关闭未加载完成的紧急详情在本次会话抑制再次自动弹出，但仍保留未读；程序清理关闭不作主动关闭，避免切换账号误抑制。稍后提醒沿用一小时。

MainWindow.UserCenter_ActionRequested(notices) → OpenUserCenterNoticeCenter → NoticeCenterWindow。RefreshUserCenter/BuildUserCenterNotices 用同一历史与已读集合更新列表，窗口只保存视图，不从文案推断状态；列表行 → MessageRequested → OpenUserCenterNotice → NoticePagerWindow。两个窗口均WindowStyle=None，复用AuthWindow样式和WindowChrome，自绘标题栏/关闭按钮并可拖动缩放；详情有返回消息列表/Esc关闭，普通详情隐藏稍后提醒，单消息隐藏分页按钮。旧Popup通知页与缩略图加载链删除，账号/外观/设备/第三方账号等菜单保留。普通详情按操作者点击打开，不因播放/编辑自动隐藏。

主窗口关闭停止队列/设备轮询并释放列表、详情与WebView；公开/账号身份分隔、未登录接收、有效期与定时发送继续保留。从紧急详情返回列表时，主窗口若已最小化则列表解除Owner并独立居中显示，已有最小化列表先恢复，关闭仍由主窗口统一释放。服务端已部署，未更新已安装程序或发送生产通知。本轮验证：主工程构建0错误、2条既有WFAC010；等级/保存/立即与定时投递22项、主程序集分流12项、消息UI与曝光29项通过，含最小化不记已读、恢复可见记一次及主动/清理关闭区别。官网现有全量360项通过。主程序集离屏画面核对默认/420px列表、紧急详情与头像未读/已读红点；真实浏览器核对普通默认、紧急选择、定时字段、内联交互/460px换行。原生工具未列出临时测试宿主，不宣称完整主窗口实测。测试窗口和临时HTTP服务已退出；真实播放/投影的前台打扰、多屏/DPI及生产下发仍待验收。

### 协议与展示

兼容协议保留v2规范化：text、image_text、poster、html，正文plain/markdown和最多3个HTTPS原生按钮，主题色、图片完整/裁切、居中/右下角/顶部窗口、开始/结束时间与优先级。这些是旧通知兼容字段，不是当前代码策略表单。旧图片单次8MiB、8192边长/32M像素、12秒超时，逐跳校验HTTPS；失败显示备用内容，不自动安装WebView2运行时。

旧客户端继续收到title/message/show_mode/expires_at，新客户端增加content。旧push-notice接口保留UUID notice_key；新策略按策略UUID生成稳定notice_key，重试不产生另一条通知。注册配置保存保留当前服务端通知，与通知管理页面分开。旧app_settings.client_notice_draft和push-notice接口保留，当前界面改用notice-policies。以下调用链与实测记录描述此前已部署的账号通知实现。

### 调用与生命周期

`push-notice → normalizeNoticeContent → publishNoticeToSupabase → saveRuntimeSettingsToSupabase → D1 mirror`。Supabase为业务写入源；D1兼容读取复用同一noticePayload/noticeEligible，筛选生效时间、截止时间、设备once回执、优先级，筛选后最多20条，并限制UTF-8通知集合24KiB；保留单条兼容字段后，为64KiB解密正文留出认证数据空间。发布校验整条通知24KiB，不内嵌大图。Supabase当前扫描上限1000条有效候选；更大活动库存需要服务端分页，不将此上限当作无限容量。

账号链仍是 verify/heartbeat → AuthService.TryShowClientNotices → AuthModuleController.BeginInvoke → MainWindow.ShowAuthServiceClientNotices；自动展示现按等级分流，普通仅提示头像，紧急走独立置顶详情，不使用ShowDialog。主窗口2秒检查用于生效/过期与紧急排队，Closed时停止；公开通知由独立设备轮询输入同一UI历史。账号切换仅清账号项，图片/WebView取消和释放保持；不新增投影输出控件。

`NoticePagerWindow.RenderCurrent → NoticeContentRenderer / NoticeHtmlView → 当前页实际可见后 shown → AuthService.HandleNoticeEventAsync → pending event queue → notice-ack`。未翻到的页不计展示；received/shown/clicked/dismissed/snoozed/error分开。客户端按账号记录once/startup/daily/always，always至少60秒冷却；稍后提醒1小时。服务端shown才写once设备回执，snoozed解除当前设备抑制。事件UUID幂等：Supabase RPC单事务、D1 batch同事务；客户端最多500条待发事件，持久化进原认证快照，下一轮通知心跳补报，每轮最多30条；400/403/404终态移除，网络/5xx保留。仍沿用10分钟通知心跳，不声称实时推送。

### 上线与回退

先应用官网仓库 `supabase/migrations/20270102090000_rich_client_notices.sql`（content_json、notice_events、record_notice_event、client_notice_statistics）；再部署共享auth-handlers及其auth函数，随后Pages后台/接口，最后按既定桌面发布流程交付客户端。迁移只增加结构，旧数据默认{}；旧客户端回执路径保留。远端迁移rich_client_notices已应用并核对记录；Supabase verify/heartbeat为v18、notice-ack为v10，Pages生产部署200dc0f5-f19a-4883-a77b-7735080928b8已成功。只替换管理页并新增两个通知JS，原44条静态资源哈希保持。保留客户端版本6.1.9.2，未安装/升版/发布桌面包，也未向客户发布示例通知。回退先关闭新活动；Pages回退到2fb1b424-46d7-4aa1-add8-e0e23f31a02b，Supabase认证处理器可恢复v17及原依赖。保留新增列/事件记录和旧正文，不删除恢复数据；新notice-ack仍兼容旧回执格式。

### 验证与后续入口

主工程dotnet build通过，0错误、2条既有WFAC010；现有官网210项测试通过；通知协议17项及UTF-8预算3项、真实SQLite下发/回执8项、主程序集离屏WPF控件/窗口构造20项通过；Wrangler Functions编译、Supabase共享处理器与后台内联JS解析通过。实际浏览器核对海报/图片、HTML渐变/动效、内联脚本改变文本、操作按钮和编辑器。本轮用原主程序集在独立STA线程运行原生WPF消息循环：760×660四种模板逐页曝光共4次，420×300四种模板与图片404回退通过；原生WebView2执行内联脚本并CapturePreview导出真实内容。发现NavigateToString在本机以data:text/html;charset=utf-8;base64导航，已只放行与本次生成文档完全一致的地址，其余外链仍拦截，只有用户发起才交浏览器。隐藏期间加载完成后恢复可见再记曝光，卡片/横幅不主动抢焦点。独立验收窗口不占用操作者Visual Studio中的主程序；该进程锁定Debug/apphost，完整主工程构建使用已有bin/McpVerification标准输出，0错误/2条既有WFAC010，不关闭用户程序。真实Supabase事务验证接收与展示分离/幂等/点击统计/稍后提醒，已回滚，notices/events/receipts均为0。线上HTML编辑预览通过，三个Edge及管理接口的参数/认证分支正常；不同DPI/多屏、完整主窗口投影免打扰、管理员实际草稿与群发业务仍待验收。Roslyn已核对展示DTO引用；CodeGraph对TryShowClientNotices未返回已知调用者，调用链按当前源码的Helpers入口核对，不依赖旧索引结论。

后续重点：完整主窗口与投影设备验收、服务端定向测试发送与版本/人群规则、全局弹窗总量上限、活动修订与服务端历史通知中心；这些不作为本轮已实现能力。

### 用户区统一入口（第一版）

未登录账号页头右侧显示蓝色“登录”按钮（34 DIP高，最小64 DIP宽，无障碍名称“登录账号”），直接Request("login")→MainWindow.UserCenter_ActionRequested→OpenUserLogin→原LoginWindow，先收起菜单。已登录显示原32 DIP刷新图标，不显示登录按钮；退出后恢复。未登录即使快照残留旧套餐也显示开通会员，不误显示续费。主源码原生按钮验收含唯一入口、点击路由、键盘焦点/无障碍、相同快照保留树及登录/退出转换；不修改服务端或已安装程序。

主界面TopMenuHostGrid保持原业务滚动区，右侧Auto列中的UserCenterView只保留账号标识/用户名，不随TopMenuScrollViewer滚动。外部铃铛与未读角标、旧BtnLogin/BtnClientNotices文字按钮已移除；最新通知仅从用户菜单进入，未读数显示在菜单行。文件菜单的主题/版本入口已删除，AI/NDI/MCP/导入及文件操作不迁移。删除原居中用户信息窗口及只被它引用的信息卡片代码，设备解绑密码确认仍保留原实现。

UserCenterView为原生UserControl/Popup，350DIP账号与二级页；浅灰底/白分组、线性图标、现有强调色和Button焦点样式保留。消息列表改为独立无外框NoticeCenterWindow（默认620×640、最小420×340），详情NoticePagerWindow（默认760×660、最小420×360）也无外框，不再保留440DIP通知Popup。外部点击/Esc关闭账号菜单，左方向键在外观/设备/第三方账号/关于作者页回账号页。未登录仍有外观、检查更新/登录按钮，也可查看公开消息。

数据单源调用：AuthService事件 → MainWindow.ShowAuthServiceClientNotices/history → RefreshUserCenter → UserCenterSnapshot → UserCenterView.UpdateSnapshot。Notify实际shown委托经WithUserCenterReadState更新会话内_readClientNoticeKeys，菜单行与通知页共享Snapshot.UnreadCount；未读数不是待弹窗队列长度。历史仍是本次会话收到的通知，不是远端完整收件箱。相同快照JSON指纹跳过RenderPage，保留控件/焦点和已载入缩略图；更新保持当前页并恢复相同Tag的按钮焦点。缩略图复用NoticeContentRenderer受限下载，切页/关闭/卸载取消，失败仍展示摘要。自动提醒在账号Popup打开时延后。

导航调用：UserCenterView.ActionRequested → MainWindow.UserCenter_ActionRequested → ApplyGlobalIconColor / ShowCustomIconColorPicker / OpenVersionUpgradeAsync / OpenPaymentWindowFromUserMenu / UnbindDeviceWithConfirm / OpenUserLogin。版本操作简化为账号菜单中的“检查更新”，行尾显示当前版本，update动作直接进入原更新流程，无独立版本管理页或额外更新说明入口。已删除BtnRollback_Click、VersionRollbackWindow及其生命周期门禁特例，更新服务的安装失败恢复与后台兼容协议不变。外观/设备/第三方账号/通知在同一Popup中切换；一级设备和第三方账号独立，账号头右侧32DIP图标刷新，不占菜单行；刷新复用AuthService.RefreshAccountInfoAsync并核对认证revision，复制硬件ID只在设备页按需读取。通知列表的notice动作 → OpenUserCenterNotice → 原NoticePagerWindow富内容详情与原回执，不建立另一套渲染器。

验证：本轮主工程标准bin/McpVerification完整构建通过，0错误/2条既有WFAC010；主程序集原生控件运行并导出账号/外观/设备/通知/未登录5态，图文缩略图显示。外部仅1个账号按钮、通知返回按钮与Left返回、Esc关闭/焦点返回、登录和未登录均直接发送update动作并关闭菜单、当前版本展示、相同快照保留控件树、未读3→2通过。UI源码中旧铃铛、版本页、回退入口与窗口引用已清除。示例截图账户/日期只属控件验收数据，本轮未启动完整主窗口或替换已安装程序，未升版/提交/发布；多DPI/多屏、主题自定义/续费/解绑/升级真实业务操作和通知跨会话历史仍待验收。Roslyn对BtnRollback_Click返回已删除的Import旧引用，当前源码核对改用rg，不据过期索引推断现状。

后续修改入口为UI/Controls/UserCenterView.xaml(.cs)、UI/MainWindow.UserCenter.cs、MainWindow.xaml/Auth/Import/Theme/Lifecycle；仅UI迁移不改变认证存储、主题字段或后台接口。保留主工程标准bin输出供查看，未建立测试工程/源码副本。可见效果在Codex指定visualizations目录保存原生PNG；不复制第二套开发环境。

套餐区采用两行信息：小团队版/大团队版与一行到期状态，免费试用与剩余天数；赠送原始天数/到期日仅悬停详情，设备额度移至设备页。绑定入口仅软件内扫码，详见[支付宝登录维护](alipay-login.md)。

第三方账号页已提供解绑入口，服务端保留原身份归属且停用绑定，先设密码后解绑；重复/冲突绑定不覆盖账号，见[支付宝维护](alipay-login.md#解绑与重复绑定约束)。

## 会员开通窗口与后台下发（当前主源码，后台已部署）

### 常规会员布局（已下发，原个人收款码）

当前为紧凑年度套餐与权益对比页（compact-vip-v3）：小团队168元/年3台，大团队268元/年7台（约22.33元/月）。删除功能演示和长介绍；13项权益中7项AI能力前置：AI 编曲、AI 制作幻灯片、AI 助手、AI 语音识别、AI 字幕、AI 工具、任意 AI 模型。AI工具两档均为“支持豆包、workbuddy（腾讯）等操作咏幕投影”，模型内容为“自由配置”；保留连接协议、配置接入与第三方费用短说明，不承诺全部第三方工具已联调。

右侧只有一个qr-frame。payment保存最后付款方式，mode是当前显示状态；data-pay点击 → 更新payment → showCode(payment)，contact-trigger“联系客服开通” → showCode(contact/上次付款方式)。客服码在原付款码框内替换，180ms向上轻滑淡入，不新增浮层、不遮盖原窗口，也不改变码框或按钮位置。再次点击或Esc恢复上次付款方式，Esc恢复按钮焦点；切换微信/支付宝直接显示对应原个人收款码。快速切换取消旧动画，减少动态偏好关闭过渡，图片错误提示按当前模式显示。

客服提示仅“备注用户账号和付款凭证。”，邮箱保留；已删除重复的“按所选金额付款，备注软件账号。付款后联系客服确认开通。”段落及manual-note样式。code-copy使用固定空间，提示与邮箱完整显示。原生ShowFallback同样原位切码，并同步客服短提示。

当前Supabase与D1同revision fc55a323-af80-42e1-95ec-c32da9d8d70c，主/备用GET200，页面与主源码仅末尾空白不同，正文一致。官网唯一源码membership-template.js与内置Default.html同步。本次只下发会员配置，不连带发布整站其他改动；原三张码、人工开通及许可保持。

App启动MembershipOfferService.Shared.RefreshAsync后台同步完整HTML/图片 → 内存Current/原子offer.json与.previous → 主窗口空闲ContactWindow.Preload → ShowMembership复用预热视图 → RenderCurrentAsync/RenderAsync → NoticeHtmlView.ShowAsync(localImages)。无边框窗口打开读取已准备快照，无“正在获取”占位；网络失败保留页面，坏图不替换整份快照，缓存损坏读previous后退内置。首次离线完整HTML和三张原码内嵌，WebView图片由内存提供。禁用配置断网不重新开放，用户正在查看时不自动换金额。ShutdownPreloaded解除事件并释放视图。

最新文案修订专项24/24通过；同一主程序集WebView加载当前HTML，980/700/390窗口两档文案完整、无横向溢出，980与700截图已核对。本次仅修改HTML文案，未重新编译或替换运行中客户端；内置源码已同步，下次正常构建带入。此前验证：会员专项24/24通过；此前当前主程序集60项检查通过，覆盖离线/缓存/坏图/禁用/单飞刷新、13权益和7AI行、268价格、三种原位切码、动画/减少动态/Esc/快速切换/错误提示、700与390宽度、文案不截断和视图复用。最终客服/default/700截图已目视核对。最新标准Debug主工程构建0错误、1条既有WFAC010；首次重跑遇到并行用户中心编辑的暂态字段缺失，读取最新源码后重跑通过，未为会员任务修改该模块。未升版、安装、提交或推送桌面版本；高DPI、真实手机扫码付款与投影设备仍待验收。

当前最小恢复资料为Canvas-archive/membership-offer.deployed.json及previous.json；回退只重新下发原会员页面，不改账号/许可。下一修改入口为Default.html的showCode、MembershipOfferService及ContactWindow.Preload/ShowMembership。验证临时缓存与WebViewFixture清理请求被执行环境拦截，暂留标准Debug目录；不更换工具绕行，不触碰真实用户缓存。

### 完整页面下发

当前主源码已退出支付宝在线付款。ContactWindow 恢复单页会员介绍，删除原生自助购买和两个标签页；默认直接加载完整自由 HTML，刷新、备用说明与缺失 Runtime 处理保留。后台人工开通内容与既有下发协议未修改。退出与验证记录见 [在线付款移除记录](vibe-pay.md)。

LoginWindow.OpenPaymentWindow 与 MainWindow.OpenPaymentWindowFromUserMenu → 无认证依赖的 ContactWindow()。页面正文由服务端 HTML/CSS/内联 JS 决定，继续复用 NoticeHtmlView 与 NoticeContentRenderer.HtmlDocument；窗口不发起支付宝在线交易、不查购买权益、不自动写会员。人工付款码和原许可/FeatureGate保持。

官网唯一源码 D:/img/cloudflare/cf-admin：管理页 #membership → membership-editor.js/css，只有标题、下发开关、页面代码、备用说明，以及预览/载入示例/保存与图片上传。编辑者直接修改 HTML 中的168为88，加入划线原价、活动海报或任意排版；无需同步一套结构化价格配置。membership-template.js 只是可替换的起始示例，客户端和服务端都不解析其套餐或价格。预览复用通知 noticeHtmlDocument，在无same-origin的sandbox iframe内运行内联脚本，和主后台数据隔离；预览不下发，保存才生效。

### 配置与素材

默认示例已改为上述紧凑年度套餐与权益对比，旧六功能场景/功能详解不再是当前页面。data-plan点击同步套餐名称、价格及选中权益列，价格取页面data-price元素；data-pay与contact-trigger共用showCode，人工付款与客服联系码在同一框内切换。客户端不从HTML价格反推会员状态。

默认内容直接可见，仅二维码及对应短说明在切换时180ms向上淡入；无定时轮播、浮层或无限动画。减少动态时关闭过渡，保留键盘焦点、aria-pressed与live-region。最新700/390宽度已验证无横向溢出；初版视觉来源注释属于历史设计，不作为当前功能演示。

独立 app_settings.key=client_membership_offer 保持 Supabase 写入源与 D1 尽力镜像，不修改原 runtime_settings、通知或开屏配置。主源故障不读取旧镜像。

- GET /api/client/membership-offer：公开JSON，no-store；只含 schema_version=1、revision、enabled、title、html、fallback_text，不接收硬件标识或客户端令牌。
- POST /api/admin/membership-offer：现有管理员 Bearer 会话，action=get/set；精确官网/备用/原后台Origin。set生成新revision。HTML最多48000字符、备用说明4000字符、标题80字符、规范化JSON最多60KiB，完整请求最多64KiB。禁用允许空HTML，启用要求有正文；超限报错而非静默截断。
- POST /api/admin/membership-assets：管理员会话，以PNG/JPEG原始请求体上传，最多2MiB，检查文件签名。Storage公共读取桶membership-assets，SHA256文件名，返回HTTPS URL；后台插入img到当前光标，不绑定微信/支付宝固定字段。图片上传并不下发，代码保存后才显示。
- Storage迁移为 supabase/migrations/20270102230000_membership_assets.sql，已应用到yongmu/xndazekofkznjnxguvys并登记迁移版本。只开放读取，写入由管理员API的service role执行，不把密钥交给浏览器或客户端；不在保存时删除旧图片。
- 官网正式初始素材 public/assets/membership/wechat.png、wechatpay.png、alipay.jpg 引用操作者提供的原图二维码区域与白色静区，原文件不改。付款码裁切前后OpenCV解码一致；微信联系码及实际手机付款仍待验收。初始路径no-cache，后台上传后使用独立内容哈希地址。

### 调用与生命周期

LoginWindow.OpenPaymentWindow / MainWindow.OpenPaymentWindowFromUserMenu → ContactWindow.ShowMembership(owner)；启动后台同步与Preload预热。Window_Loaded → RenderCurrentAsync → RenderAsync(Current) → NoticeHtmlView.ShowAsync(localImages) → WebView2.NavigateToString。Refresh_Click → MembershipOfferService.RefreshAsync(force:true)，完整新快照成功后再渲染；DTO仅为页面信封，原签名许可与FeatureGate独立保持。

服务配置请求每个域名8秒（含正文和图片），JSON最多64KiB，图片每张最多2MiB、合计6MiB，不跟随重定向、不携客户令牌，复用RemoteHttpTransport。后台刷新5分钟节流且单飞；失败保留Current，disabled只显示备用说明。关闭隐藏保留预热视图，退出ShutdownPreloaded释放；缺失Runtime原生备用仍保留安装入口。

NoticeHtmlView维持通知已有边界：不暴露宿主对象/消息桥，不授予权限、下载或脚本弹窗；CSP允许内联样式/脚本与HTTPS图片，关闭网络脚本/表单/嵌套页/fetch，用户点击HTTPS外链交系统浏览器。HTML代码是页面交互，不是桌面代码热更新。

### WebView2交付

项目已引用Microsoft.Web.WebView2 1.0.2903.40。编译/发布必须带 Microsoft.Web.WebView2.Core.dll、Microsoft.Web.WebView2.Wpf.dll、WebView2Loader.dll；.NET self-contained不包括浏览器Runtime。本轮补齐 build-release.yml 的发布依赖检查、增量包requiredFiles以及ZIP条目断言，避免旧更新白名单漏掉三个DLL。此轮没有生成/发布新的安装包或更新ZIP。

默认使用系统的Evergreen WebView2 Runtime，缺失时安装微软运行时。Windows11预装、符合条件的Windows10普遍已有，仍保留缺失检测；现有Edge浏览器安装不作为Runtime检测依据。离线部署可一次携带Evergreen离线安装器，安装阶段处理，而不是每个增量包重复携带完整内核。Fixed Version需要打包并维护整套浏览器二进制，本方案未选择它。参考：[微软分发说明](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/distribution)、[Evergreen与Fixed Version](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/evergreen-vs-fixed-version)。

### 历史验证与首次后台部署记录

以下保留初版开发与首次部署证据（含旧278元套餐和六功能演示）；当前价格、交互、下发revision、缓存策略及验证以本节顶部“常规会员布局”为准。

主工程 Release构建通过，0错误/2既有WFAC010。Debug标准apphost被操作者运行进程锁定，未结束该程序，改用标准bin/Release；不建立源码副本或测试工程。默认页视觉轮仅改官网HTML示例与已有测试，无新增C#修改。会员内容19项专项通过；全量早次279项通过，最终重跑279项中277通过、2个支付宝完成流程用例失败（期望canvas_alipay_complete，当前调用canvas_alipay_resolve），不将全量称为最终通过，本轮未修改支付宝服务；此前Wrangler Functions编译通过，YAML解析和差异检查通过。最终模板21420字符、配置23697字节，启用状态仍为false，未发布示例。

代码编辑页的无头Chromium10项通过：初次读取失败仍可重试、HTML读取、内联付款切换、88元文本修改与HTML保存、任意布局脚本、隔离预览与fetch阻断、图片上传插入、窄屏。管理员接口使用mock，没有线上写入。主Release程序集在独立STA窗口实际使用本机WebView2 Runtime159.0.4402.78，默认页六种功能切换、套餐摘要278、付款切换、关闭宿主桥、窄视口、disabled备用和关闭释放通过，并CapturePreview截图。另在子进程设置不存在的WebView2目录，验证缺失Runtime显示备用说明与安装按钮，不改变系统运行时。双域名503隐藏旧页与刷新恢复通过。视觉轮Chromium再验六功能、套餐/付款/联系、五宽度、实际动效/减少动态、键盘焦点、四组文本配色对比、168→88初始摘要一致及二维码错误回退，无页面异常；图片走本地素材mock，不冒充线上图片成功。真实手机扫码、付款到账、线上素材读取与客户DPI仍待验收。

会员后台已部署：Cloudflare auth-cf/master生产732e4f66-d038-46a7-83ab-f44168a172cf（https://732e4f66.auth-cf.pages.dev），上一正式部署dc809727-207c-4aea-ad59-ed4d90963ca7。既有54条静态资源保留48条原hash；本次替换管理页、两条会员编辑器和三张二维码，新增membership-content.js与membership-template.js，最终56条，无丢失资源。未提交/推送源码，不重新部署Supabase认证函数；客户端未升版、安装或发布。

主源此前没有client_membership_offer记录，本轮经本地validateMembershipOffer后仅插入缺失配置（ON CONFLICT DO NOTHING），revision=membership-2027-01-02T06:59:38.028Z，enabled=true，23833字节；小团队168元/年3台、大团队278元/年7台，无88元示例活动。D1以同revision写入镜像，Supabase为唯一主源。账号33、许可33、设备30部署前后相同。三域yongmu.com.cn/019890311.xyz/wx.019890311.xyz均200、no-store、HTML与本地示例完全一致；8条更改/新增资源逐条SHA256一致。未登录管理员接口返回403，外部Origin403，保持现有会话校验；实际登录后编辑保存与会员上传API带会话操作未代用户执行。

真实主Release程序集读取线上接口 → NoticeHtmlView → WebView2成功加载3张线上二维码（自然宽873/692/762），六功能切换、278元套餐、支付宝付款切换和刷新通过，保存线上CapturePreview。Storage通过已登录Supabase CLI上传独立验证图，公开读取200且SHA256一致，验证后已删除该测试对象；不把这项说成已测试带管理员会话的HTTP上传端点。当前已安装的旧客户端仍保留旧窗口，首轮按既定桌面发布链更新后，日后改价、二维码和排版仅保存后台代码即可。

后台入口：https://yongmu.com.cn/Sxisng820-8382-xid.html#membership（备用域名同路径）。修改页面代码 → 预览 → 保存并下发；上传图片 → 插入img → 保存才生效。无需重新部署网站或编译客户端来修改已支持的页面内容。

回退优先后台关闭enabled或重新保存原页面代码。整体Pages回退目标dc809727-207c-4aea-ad59-ed4d90963ca7是旧固定字段协议：先核对仍为上述初始化revision，保存当前内容后恢复此前缺失的记录状态与D1镜像，再在Cloudflare控制台回退；若操作者已修改revision，不自动清除其页面。保留Storage桶、正式二维码和迁移记录，不回退其他会话认证和支付宝修改。注册邮件仍走原说明，不把本轮宣称为全部营销话术已经同步。知识与调用入口原位维护，不保留旧固定套餐设计作为当前实现。


## 支付宝扫码账号分流

客户端扫码刷新：正常二维码旁和选择页标题右侧增加可聚焦刷新图标，过期保留码框内重试；刷新取消旧扫码/选择后生成新事务，加载/验签/提交禁用、2秒防连点。绑定窗口同步保护。当前主工程0错误/2既有警告、原生主题fixture33项通过，手机实扫未验证；后端未改。详细规则见支付宝维护“登录界面与简化流程”。

当前客户端支持首次扫码后明确创建或绑定已有账号；原账号密码在服务端验证，保留许可及设备策略，未知身份不自动注册。20270102233000_alipay_account_choice及canvas-auth-alipay已部署，不覆盖并行会员素材迁移；手机号继续不采集。全量最终重跑343项通过，旧complete断言已同步resolve。源码构建和加密事务已验证，真实手机确认、账号注销与合并仍待完成。详见[支付宝维护](alipay-login.md#扫码后的账号选择当前实现)。

自定义VIP显示：AuthService.AccountIsVip/AccountLicenseType/RemainingDays/ExpiresAt → MainWindow.RefreshUserCenter → UserCenterSnapshot → UserCenterView.RenderAccount。trial+IsVip=true仍显示“VIP 会员”，副标题优先显示“剩余 N 天”，下一行保留真实日期“yyyy.MM.dd 到期”；没有到期日的有效VIP显示“长期有效”，失效保持“已到期”。trial且非VIP仍显示免费试用/剩余天数；小团队和大团队名称不变。仅调整客户端显示分支，不修改数据库、许可类型、到期日、设备额度或续费动作，不根据设备数猜套餐。当前主源码bin/McpVerification构建0错误/2既有WFAC010，原生WPF主题fixture24项通过并已目视核对，截图为示例数据；实际运行旧程序未替换，未升版或发布。后续入口为UI/Controls/UserCenterView.xaml.cs的RenderAccount。

会员剩余天数与日期：UserCenterView.RenderAccount对已登录且有效的有限期套餐优先显示13 DIP中等字重“剩余 N 天”，其下12 DIP次级文字“yyyy.MM.dd 到期”，小团队/大团队/自定义VIP/免费试用共用此显示规则，不把两条信息挤在一行导致截断。天数来自AuthService.RemainingDays（既有GetEffectiveRemainingDays估算服务器时间并向上取整）→MainWindow.RefreshUserCenter→UserCenterSnapshot.RemainingDays；控件只防负值，不另算系统日期。有效且0天显示“今日到期”，无到期日的VIP仍“长期有效”、失效仍“已到期”并保留日期，未登录隐藏残留日期。赠送天数仍放悬停，不改许可、设备或续费动作。当前主工程bin/McpVerification构建0错误/2既有WFAC010，WPF主题fixture24项覆盖300/1/0天、试用、长期、过期、未登录、各套餐与文本宽度；当前离屏正常/试用图已目视核对，真实客户DPI/运行程序仍未替换。无后端改动或部署，无升版、安装、提交和发布。下次入口仍RenderAccount。


## 支付宝手机回调等待页

回调GET直接在服务器确认身份，同时流式输出等待页和最终结果，不依赖手机同源POST，电脑沿用status查询并显示阶段/等待秒数和网络重试。独立Worker仅部署固定回调路由，wx CNAME目标不变、代理开启；其他未发布会员/支付功能不随本次上线。主构建、373后端测试、28原生反馈检查及线上GET/POST/首页通过，真实手机新扫码仍待验证。详情和回退：[支付宝维护](alipay-login.md#手机回调与电脑等待反馈已实现并部署)。

回调兼容修复证据：上一版移动端fetch/POST依赖导致操作者截图只显示“连接较慢”，最近真实事务pending且exchange_started_at为空；不把原因猜成RSA/OpenID/会员错误。当前已撤掉该依赖，2027-01-02T07:59:18Z更新原canvas-alipay-callback，不改变route、DNS代理、Supabase密钥或账号数据。使用新合成事务（callback-server-flow-verification）的完整线上测试：真实客户端加密start → 不运行浏览器脚本的callback GET → 流首等待/流末结果 → 加密status；exchange_started_at已存在，status为failed且已取消，因为提交了故意无效code，这是换码路径到达的预期结果，不冒充真人登录。线上HTTP200包含waiting/result，client_fetch=false、unknown=false；未读取/重放客户auth_code，用户/会员/设备未变。373全量测试通过，当前未修改C#不另行编译。当前手机旧页面需退出，电脑刷新新二维码重新确认；真人新扫码成功仍待操作者确认。源入口functions/api/auth/alipay/callback.js的onRequestGet/processCallback、functions/_utils/alipay-callback-page.js的callbackWaitingShell/callbackResultSection及scripts/alipay-callback-worker.mjs的ctx.waitUntil。临时bundled worker完成部署后清理，正式源和toml保留，无新源码副本。
