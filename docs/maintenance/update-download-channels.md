# 自动更新下载通道

## 职责与协议

更新下载与图片远程配置是独立业务，不共用图片模块或执行远程代码。
客户端从现有可信版本接口请求 `action=update-package`、指定版本和 `manifest_schema=2`。
服务端回应 `success`、`manifest_schema`、`update_package`，清单字段：

```json
{
  "schema_version": 2,
  "version": "6.1.7.2",
  "file_name": "Canvas-Update.zip",
  "size": 1024,
  "sha256": "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
  "expires_at": 1800000000,
  "download_urls": [
    "https://DOWNLOAD_HOST/api/download?kind=update&version=6.1.7.2&line=1",
    "https://NETDISK_HOST/raw/v6.1.7.2/Canvas-Update.zip"
  ]
}
```

例子的 hash、大小、时间和域名仅为格式示例，不能作为真实安装包清单。
v2 中 `url` 仅为可选来源说明，客户端不从它拼接下载地址或识别供应商。
清单只支持现有 ZIP 更新安装方式；未知协议版本拒绝，未知扩展字段忽略。
v2 的 HTTPS 下载地址、查询参数和路径由服务端决定；最多 128 项是资源保护上限，不静默截掉后续线路。

## 配置和顺序

网站后台入口为独立“下载通道”模块，支持新增、上移、下移、删除线路、选择策略和顺序预览。
管理员 API 为 `/api/admin/download-channels`，复用现有管理员会话验证，只读写下载字段。
配置以 `app_settings.download_channels` 独立键保存，写入 Supabase 并镜像到 D1；不覆盖试用天数、通知、支付等运营设置。
旧配置尚未迁移时读取 `runtime_settings` 中的原下载字段，首次保存独立通道后以新键为准。
官网与客户端版本接口都读取独立通道；运营配置保存会保护最新下载字段，不能把旧页面缓存重新写成通道配置。
Supabase/D1 写入不是跨库原子事务；失败应重试并重新读取确认，不宣称无并发竞态。

- `download_strategy` 支持 `github-first`（默认）、`netdisk-first`、`custom`。默认延续先 GitHub 全部失败再尝试网盘；网盘优先反过来；自定义可交错为 GitHub1 → 网盘1 → GitHub2 → 网盘2。
- 自定义顺序存于 `download_custom_order`，元素为 `{kind,url}`，kind 为 `github`、`netdisk-base` 或 `netdisk-direct`。以地址而非易漂移的行号识别线路，服务端在生成清单时才映射 GitHub 行号。删除/停用的地址不复活，新地址追加到末尾；省略的现有地址也补齐，不能静默丢弃备用。
- 后台与服务端共用纯函数 `buildDownloadRouteOrder`，预览顺序与实际清单一致。每条网盘基础地址的 `v`、`V` 两个兼容候选相邻；一个来源成功后不请求后续来源。
- 服务端将启用的 `github_proxy_prefixes` 按其原配置行号映射到网站 `/api/download`，普通代理与多线入口均复用网站解析/流式传输逻辑；来源知识和策略只在服务端，客户端无须再升级。
- 后台“更新包直链”对应现有字段 `update_download_urls`。每行完整 HTTPS 文件 URL，支持 `{version}`、`{file_name}`；签名 URL 内的逗号不作为分隔符。此列表非空时，替代网盘基础地址生成的候选，与 GitHub 的优先关系由策略决定。
- 备用直链列表为空时，网盘组由 `update_base_urls` 按保存顺序生成同版本完整地址。每个网盘按 `v版本`、`V版本` 兼容顺序尝试。
- GitHub 开关只影响自动生成的 GitHub 网站线路，不关闭网盘或手工配置的通道。网盘分享网页不是文件直链。
- 客户端对 v2 不自行拼接地址，不按测速或历史成功/失败记录重排，不附加内置网盘备用源。

## 刷新、身份与失败处理

下载前绕过客户端清单缓存，刷新同版本最新清单，随后固定本次顺序与包身份。
后台缓存仅缓存包元数据，不缓存线路顺序；清单有效期 5 分钟。
服务端从正式 GitHub Release 取得大小与 SHA-256；没有可用 Release 时，可从配置网盘的 `v版本/update-package.json` 或 `V版本/update-package.json` 读取同版本的 `version/file_name/size/sha256`，以支持纯网盘发布。
只有 files.txt、没有可验证包元数据的历史版本保留旧协议兼容路径；服务端明确返回 v2 空/无效清单时不能静默降级。
收到 v2 后刷新失败、清单过期、不支持的协议、非法 URL 或文件名均拒绝继续使用旧通道。
HTTP/本地地址、URL 凭据、片段和 GitHub 官方直连不可用于 v2；重定向同样检查。URL 在清单及重定向中通过规则检查，但未实现 DNS 解析地址钉扎。
下载按顺序重试/切换，校验精确字节数与 SHA-256，超出清单大小立即停止；成功后才解压，取消或失败清理本次临时目录。

## 兼容与边界

旧客户端不声明 `manifest_schema=2`，服务端继续返回旧版普通代理前缀清单。
新客户端仍能读取旧服务端 v1 清单；只有 v2 使用纯服务端控制的统一下载计划。
常规增删、排序、替换下载地址与聚合选路只改后台。变更可信配置入口、传输协议或安装包格式仍可能需要升级客户端。
当前信任基础为自有 HTTPS 配置接口及其包元数据，尚未加入独立公钥清单签名；哈希不等于发布者签名。
