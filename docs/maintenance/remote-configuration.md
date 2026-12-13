# 可扩展远程配置通道与开屏素材同步

日期：2026-12-13。对象：`D:/img/Canvas` 主源码及 `D:/img/cloudflare/cf-admin` 官网源。

## 1. 目标与边界

建立客户端长期可扩展的远程配置通道。开屏图片是第一个消费者，不是通道本身。官网只保存、下发 JSON 配置，不上传或代理图片；GitHub 存放公开图片，客户端下载并缓存。不得把图库管理、账号验证、版本升级、可执行代码热更新与此通道耦合。

本轮实现源码和验证，不升版、安装、提交、推送或部署。生产接口与真实 GitHub 图片清单需要部署、发布配置后才能启用；默认关闭在线开屏，现有本地素材保持可用。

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
- 官网管理员 `POST /api/admin/runtime-config`：复用现有管理员验证，`action=get|set`；没有素材上传或新管理页面。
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

首期不自动清理历史资源，以确保不误删其他实例正在使用的文件或用户数据。素材写入使用跨进程独占锁，素材目录限制 512 MiB / 2048 文件，达到上限停止新写入并保留当前快照。后续垃圾回收需单独设计跨实例锁和保留策略，不能混入 UI 随机选择逻辑。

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

新增模块时：定义独立配置结构 → 实现 `IRemoteConfigurationHandler` → 注册 DI → 在 `modules` 下发布该模块。不要在通道中增加 splash/notice 等分支，也不要把可执行脚本、DLL 或命令作为配置解释执行。

## 7. 发布配置操作

1. 在 GitHub 独立公开素材仓库/Release 上传带版本的图片，不反复覆盖同名内容。
2. 本地计算真实 SHA-256 和字节数，填写原始地址及可选加速地址。
3. 使用已有管理员会话向 `/api/admin/runtime-config` 发送 `{"action":"set","config":完整协议对象}`；凭据只用 Authorization，不写入文档、源码或客户端。
4. 读取公开接口确认 revision 和清单。未部署前此入口不可视为已上线。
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

返回：[模块维护索引](README.md) · [文档总索引](../README.md)
