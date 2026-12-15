# yongmu MCP · 统一程序接口

## 用户入口

1. 主程序 `文件 → MCP`。AI 与 MCP 为同级入口，MCP 位于 AI 下方。
2. 选择真实局域网 IPv4 网卡，点“启用”。默认不自动启用，重启程序需再次手动启用。
3. 窗口显示 `http://局域网地址:端口/mcp`，点“复制连接信息”取得 URL 和 Bearer 令牌。
4. 在支持 Streamable HTTP 的 MCP 客户端中配置连接。点“停用”或退出主程序停止监听；普通重启保留令牌。

单一工作台：左侧切换连接控制、创作与使用指南、访问安全 / KEY。说明嵌入当前窗口，KEY 重置采用窗口内二次确认，不再另开说明或确认表单。
客户可分享的离线页：[MCP 使用说明与当前支持功能](../usage/canvas-mcp.html)。

## 令牌持久化与重启

`CanvasMcpConnectionStore` 将令牌、所选地址和实际端口以 Windows 当前用户 DPAPI 加密写入
`%LOCALAPPDATA%\CanvasCast\Automation\mcp-connection.dat`。不保存自动启用状态；主程序重启后仍须手动开启。
同一 URL 下普通重启不需重新配置客户端，地址 / 端口变化时仅更新 URL。端口被占用时使用分配端口并记住实际值，
不因为端口回退更换令牌。IP 由网络决定，不能保证 DHCP 或换网后不变。

“重置访问令牌”需要用户确认，成功后持久保存新令牌并关闭现有服务；旧客户端须重新配置。
取消不写入、不停止服务。普通读取遇到损坏不会悄悄生成新令牌，显式重置可修复损坏；写入失败不报告重置成功。
初次从旧临时令牌实现过渡需复制一次新令牌。进程间命名互斥与原子替换防止并发写入损坏。
复制令牌仍是安全敏感操作，持久化不降低 HTTP / 局域网安全边界。

窗口使用主程序现有对话框主题，区分连接设置、服务地址和安全提示。未开启时主操作为“开启局域网控制”，
开启后变为“复制连接信息”，同时出现“关闭 MCP”；网卡在开启期间锁定，避免显示地址与实际监听不一致。
安全细节可展开，令牌不在窗口中明文显示。窗口支持缩放、键盘焦点与 Esc 关闭；关闭窗口不停止服务。

复制信息中的 `mcpServers.yongmu.url` 和 `headers.Authorization` 适用于支持此格式的客户端；
Codex 使用对应的 `url` 和 `http_headers.Authorization`，例如（填入本次连接的真实值）：

```toml
[mcp_servers.yongmu]
url = "http://HOST:PORT/mcp"
http_headers = { Authorization = "Bearer TOKEN" }
```

连接信息是访问凭据，不公开、不提交到 Git，也不放入截图或日志。服务只绑定所选的私网 IPv4，
不是所有网卡；优先使用有线 / Wi-Fi 网卡，虚拟网卡是否可达由网络环境决定。默认端口 8765，
被占用时使用操作系统分配端口，窗口显示实际端口。`CANVAS_MCP_PORT` 可覆盖首选端口。
兼容选项读取器保留 `CANVAS_MCP_ENABLED=1` 和 `CANVAS_MCP_TOKEN`，但主窗口启动不据此自动授权服务。

## 网络和安全边界

- 局域网地址只对可路由到该网卡的客户端有效。异地客户需要 VPN、可信隧道或中继；复制地址到聊天并不建立连接。
- 当前服务使用 HTTP，不适合公网端口转发或不可信局域网；异地方案应提供 TLS / 加密链路及明确的客户授权。
- 所有端点均检查 Host、Origin（如存在）及 Bearer 令牌；令牌不放入 URL。
- 请求头最多 32 KiB、请求体最多 4 MiB，每连接最多 2 分钟，同时最多处理 16 个连接；工具串行进入 UI 线程。
- 不自动安装 MCP 客户端，不自动添加防火墙规则，不绕过授权 / 许可。若 Windows 防火墙阻止连接，只允许可信专用网络。
- 关闭服务会取消连接并停止接收新请求；已经进入主程序保存流程的操作可能已提交，不等于撤销已完成编辑。

## 协议与当前功能

HTTP 端点 `/mcp` 提供无会话 Streamable HTTP：initialize、ping、tools/list、tools/call；
通知返回 HTTP 202 空响应；不提供 SSE 推送，GET /mcp 返回 405。
辅助端点 `/mcp/health`、`/mcp/tools`、`/mcp/tools/call` 同样需要令牌。

当前工具包括：窗口状态、幻灯片状态、选择 / 移动 / 编辑文本框、保存幻灯片、
码谱状态、修改谱文、切换版式、翻页、当前预览 PNG 和最近操作结果，以及 AI 新谱目录、草稿预览和确认新建。
码谱规则见 [structured-scores.md](structured-scores.md)。

这不是“软件所有功能已接入”。圣经、媒体、歌词、投影控制等接口须分别绑定
已有业务入口、许可检查和保存 / 撤销语义后才能增加。SKILLS 只是客户端操作指南，不能代替服务、
网络通路或访问授权。当前本地技能位于 `skills/canvas-mcp/SKILL.md`；复制给另一台机器的客户端后使用。

源码构建、已安装程序、发布包和真实客户连通性是不同验收层次，不因构建成功就视为客户已安装或已连接。

## AI 从零编谱（核心创作流程）

AI 助手接收客户截图或描述，整理完整谱文，不要求客户学习源码。截图理解由外部 AI 完成；MCP 不内置视觉模型。
`get_score_folders` 读取已导入本地目录，`preview_structured_score` 调用 `StructuredScoreDocument.Render` 正式引擎生成
草稿 / PNG；核对后 `create_structured_score` 从同一 draftId 调用 `CreateInFolder` 新建、通过现有 ImportManager 登记。
新谱工具加本轮5项排版/画布草稿工具，使当前目录为21项。草稿最多4份、30分钟，保存在会话中，不伪装成已保存文件。
同名不覆盖，保存后登记失败保留文件，重试同一草稿不重复创建。已保存文件变化后拒绝重复覆盖。
`openAfterCreate` 默认 false；显式 true 时若现场投影或本地码谱编辑器使用中，仍只保存，不自动换画面。
本轮不是程序内直接使用视觉模型识谱，亦不声明AI识谱或客户机器的业务验收已通过。

## 统一扩展架构（2026-12-13）

服务身份、连接配置名称统一为 `yongmu`。保留现有 `/mcp` 地址、工具名称、DPAPI 凭据文件和 KEY，
命名调整不需要重装、不重新生成 KEY。客户端配置键改为 yongmu；不要同时维护两个重复的连接。

- `YongMuMcpHost`：网络生命周期、端口回退、持久 KEY 与复制连接信息；无 WPF 或业务模块依赖。
- `IYongMuMcpModule` / `YongMuMcpModule`：模块同时提供工具定义与处理器，定义和执行必须一一对应。
- `YongMuMcpToolRegistry`：唯一运行时目录、分发、错误与最近结果；原子注册、重复检查、初始化后冻结。
- `CanvasMcpLocalServer` / `CanvasMcpJsonRpcRouter`：只处理鉴权与协议，通过注入的运行时目录列工具，不识别业务名。
- 内置 `application`、`text-editor`、`scores` 三个模块：各自定义位于 YongMuApplicationTools、YongMuTextEditorTools、
  YongMuScoreTools；主窗口适配分别为 MainWindow.McpApplication / McpTextEditor / McpScores。
- `MainWindow.McpModules` 是装配入口；新增模块只新增自己的定义/处理器并注册，不追加主窗口巨型 switch，
  不改 HTTP 或 JSON-RPC 协议，也不把以后未实现的功能先放进工具列表。
- 主窗口仍负责 Dispatcher/UI 接入，已有保存、关键帧和投影保护由业务入口保留。运行时不支持热插拔注册，
  扩展是源码模块开发，并非把“所有功能”声明为已实现。

客户指南只保留三步：连接、发送图片或想法、完成后按位置打开。不显示工具代码或参数。
AI 客户端负责自动识别、预览检查、创建和告知位置；识别含糊处询问，保存/登记失败必须明确报告。

### 当前谱排版/画布扩展（2026-12-14）

新增 `preview_structured_score_edit`、`get_structured_score_canvas`、`preview_structured_score_canvas_edit`、
`commit_structured_score_edit` 和 `undo_structured_score_edit`，仍在 scores 模块注册，协议/连接/KEY不变。
`CanvasMcpScoreEditingService` 只产生当前谱的内存草稿；原生渲染预览不写原文件、不切换现场画面。
读取全状态SHA后修改模板、分页、有限布局参数或批量元素平移/组缩放；用户确认才走主程序保存。
真实元素坐标按页面像素，整行移动应包含全部相关音符、歌词、八度点、减时线、小节线和连线。
重复/未知id、非有限数字、越界、漏行/超高分页、草稿过期、状态变化均拒绝。
确认应用/单次撤销仍检查本地编辑器、文件身份、关键帧及投影锁；不提供跨页搬运、自动碰撞消除或自动美观保证。
JSON-RPC 的预览image同时返回draftId、saved=false和expectedStateSha256，客户端不能把预览报成保存。
`create_structured_score` 成功结果同时含真实 `path` 和 `openLocation`，客户端据此告知用户，不用猜测保存目录。
