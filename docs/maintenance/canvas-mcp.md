# yongmu MCP · 统一程序接口

## 用户入口

1. 主程序 `文件 → MCP`。AI 与 MCP 为同级入口，MCP 位于 AI 下方。
2. 连接模式固定为“本机（127.0.0.1）”，无需选择网卡，点“启用”。首次及旧配置默认关闭，成功启用后下次启动自动恢复。
3. 默认地址为 `http://127.0.0.1:8765/mcp`，已有自定义端口则保留；点“复制配置信息给 AI”取得 URL 和 Bearer 令牌。
4. 在支持 Streamable HTTP 的 MCP 客户端中配置连接。点“停用”或退出主程序停止监听；普通重启保留令牌。

顶部切换连接、功能模块、使用说明、KEY 管理。说明嵌入当前窗口，KEY 重置采用窗口内二次确认，不再另开说明或确认表单。
客户可分享的离线页：[MCP 使用说明与当前支持功能](../usage/canvas-mcp.html)。

## 令牌持久化与重启

`CanvasMcpConnectionStore` 将令牌、本机地址和实际端口以 Windows 当前用户 DPAPI 加密写入
`%LOCALAPPDATA%\CanvasCast\Automation\mcp-connection.dat`。同一记录的 EnabledOnStartup 保存启用偏好，EnabledModules 保存模块 ID 白名单（缺失用默认，空数组全部关闭）。
MainWindow 首次 ContentRendered → RestoreCanvasMcp → 只读 Preferences；先应用模块，再按偏好启动。成功监听后 RememberEndpoint 原子保存地址、端口和启用状态。
退出 Stop 仅释放本次服务；手动 Disable 先 Stop 再清除偏好，写失败提示仍可能自动启用。自动启动失败可重试或取消自动启用。重置 KEY 同时清除自动启用，正常保留模块选择。
本机地址不随 Wi-Fi、DHCP、网卡或网络切换变化。旧私网地址配置仍可读取，成功启用后迁移为 `127.0.0.1`，保留已有端口和 KEY；
旧客户端只需更新一次 URL。默认端口 8765，已有明确配置的端口继续使用。端口被占用时明确报错，不静默改用随机端口、不改写保存配置。

“重置访问令牌”需要用户确认，成功后持久保存新令牌并关闭现有服务；旧客户端须重新配置。
取消不写入、不停止服务。普通读取遇到损坏不会悄悄生成新令牌，显式重置可修复损坏；写入失败不报告重置成功。
初次从旧临时令牌实现过渡需复制一次新令牌。进程间命名互斥与原子替换防止并发写入损坏。
复制令牌仍是安全敏感操作；本机模式不取消 Bearer 校验或现有账号功能许可。

连接页使用独立的启用/停用按钮与“复制配置信息给 AI”按钮；状态取自 IsRunning。KEY 不明文展示。Esc 优先取消重置，关闭窗口不停止服务。

### 功能模块

YongMuMcpToolRegistry.Options 维护用户名称和默认值，工具数从已注册的模块生成。常规、技能、在线搜歌谱、码谱、幻灯片、文本、歌词、媒体库、圣经默认勾选（9 个模块、69 个工具）；其他按需开放。
Module_Click → SaveModuleSelection → SaveModules 写入成功后 SetEnabledModules 替换只读快照并清空最近结果。写入失败回滚勾选。工具发现、模块目录、操作详情和 ExecuteAsync 均按快照过滤，直接调用已停用工具返回 module_disabled。客户端需刷新工具列表；进行中的业务不会回滚。
界面操作排除 MCP 设置窗口；通用点击和赋值跨模块，仅全选时开放，延后调度前再次复核。勾选不代替账号许可，不启动投影或设备。

复制信息中的 `mcpServers.yongmu.url` 和 `headers.Authorization` 适用于支持此格式的客户端；
Codex 使用对应的 `url` 和 `http_headers.Authorization`，例如（填入本次连接的真实值）：

```toml
[mcp_servers.yongmu]
url = "http://127.0.0.1:8765/mcp"
http_headers = { Authorization = "Bearer TOKEN" }
```

连接信息是访问凭据，不公开、不提交到 Git，也不放入截图或日志。服务只绑定 IPv4 回环 `127.0.0.1`，不监听私网或全部网卡；
AI 的 MCP 客户端与主程序须在同一台电脑。上述示例使用默认端口，实际以复制配置为准。`CANVAS_MCP_PORT` 可显式覆盖保存端口，值须为 1–65535；
占用时提示关闭占用程序再重试。`CreateLan/GetLanAddresses` 只保留底层兼容入口，主窗口和 `YongMuMcpHost.Start()` 不调用它们。
兼容选项读取器保留 `CANVAS_MCP_ENABLED=1` 和 `CANVAS_MCP_TOKEN`，但主窗口启动不据此自动授权服务。

## 网络和安全边界

- 本机回环只供同一电脑上的 MCP 客户端访问；远程 / 云端 AI 需通过本机客户端或代理连接。复制地址到聊天并不建立连接。
- 当前连接使用本机 HTTP，不开放 LAN / 公网监听，不自动安装客户端或远程中继。在线搜索仍依赖主程序的外网连接。
- 所有端点均检查 Host、Origin（如存在）及 Bearer 令牌；令牌不放入 URL。
- 请求头最多 32 KiB、请求体最多 4 MiB，每连接最多 2 分钟，同时最多处理 16 个连接；工具串行进入 UI 线程。
- 不自动添加防火墙规则；本机连接仍使用当前账号授权 / 许可，连接 KEY 不激活付费模块。
- 关闭服务会取消连接并停止接收新请求；已经进入主程序保存流程的操作可能已提交，不等于撤销已完成编辑。

## 协议与当前功能

HTTP 端点 `/mcp` 提供无会话 Streamable HTTP：initialize、ping、tools/list、tools/call；
通知返回 HTTP 202 空响应；不提供 SSE 推送，GET /mcp 返回 405。
辅助端点 `/mcp/health`、`/mcp/tools`、`/mcp/tools/call` 同样需要令牌。

当前工具包括：窗口状态、幻灯片状态、选择 / 移动 / 编辑文本框、保存幻灯片、
码谱状态、修改谱文、切换版式、翻页、当前预览 PNG 和最近操作结果，以及 AI 新谱目录、草稿预览和确认新建。
码谱规则见 [structured-scores.md](structured-scores.md)。

幻灯片项目/页面管理、布局读写、在线搜索、媒体、圣经、投影、NDI、AI面板及字幕已接入，详见下节。这不是“软件所有功能已接入”。歌词编辑、关键帧、合成播放、完整分割和高级设置等接口须继续分别绑定
已有业务入口、许可检查和保存 / 撤销语义后才能增加。SKILLS 只是客户端操作指南，不能代替服务、
客户端通路或访问授权。当前本地技能位于 `skills/canvas-mcp/SKILL.md`；与同机 MCP 客户端配合使用。

源码构建、已安装程序、发布包和真实客户连通性是不同验收层次，不因构建成功就视为客户已安装或已连接。

## AI 从零编谱（核心创作流程）

AI 助手接收客户截图或描述，整理完整谱文，不要求客户学习源码。截图理解由外部 AI 完成；MCP 不内置视觉模型。
`get_score_folders` 读取已导入本地目录，`preview_structured_score` 调用 `StructuredScoreDocument.Render` 正式引擎生成
草稿 / PNG；核对后 `create_structured_score` 从同一 draftId 调用 `CreateInFolder` 新建、通过现有 ImportManager 登记。
当前工具数量以运行时 tools/list 为准。草稿最多4份、30分钟，保存在会话中，不伪装成已保存文件。
同名不覆盖，保存后登记失败保留文件，重试同一草稿不重复创建。已保存文件变化后拒绝重复覆盖。
`openAfterCreate` 默认 false；显式 true 时若现场投影或本地码谱编辑器使用中，仍只保存，不自动换画面。
本轮不是程序内直接使用视觉模型识谱，亦不声明AI识谱或客户机器的业务验收已通过。

## 统一扩展架构（2026-12-13）

服务身份、连接配置名称统一为 `yongmu`。保留现有 `/mcp` 地址、工具名称、DPAPI 凭据文件和 KEY，
命名调整不需要重装、不重新生成 KEY。客户端配置键改为 yongmu；不要同时维护两个重复的连接。

- `YongMuMcpHost`：本机监听生命周期、固定端口、持久 KEY 与复制配置信息给 AI；无 WPF 或业务模块依赖。
- `IYongMuMcpModule` / `YongMuMcpModule`：模块同时提供工具定义与处理器，定义和执行必须一一对应。
- `YongMuMcpToolRegistry`：唯一运行时目录、分发、错误与最近结果；原子注册、重复检查、初始化后冻结。
- `CanvasMcpLocalServer` / `CanvasMcpJsonRpcRouter`：只处理鉴权与协议，通过注入的运行时目录列工具，不识别业务名。
- 当前17个模块：`online-scores/application/text-editor/slides/scores/assistant/media/bible/projection/ndi/ai-panel/caption/ui-actions/lyrics/transport/split/transfer`。
  旧定义位于YongMuApplicationTools/YongMuTextEditorTools/YongMuScoreTools，新工作台定义位于YongMuWorkspaceTools；
  MainWindow.McpModules装配对应Mcp适配，无坐标点击或反射任意方法入口。
- `MainWindow.McpModules` 是装配入口；新增模块只新增自己的定义/处理器并注册，不追加主窗口巨型 switch，
  不改 HTTP 或 JSON-RPC 协议，也不把以后未实现的功能先放进工具列表。
- 主窗口仍负责 Dispatcher/UI 接入，已有保存、关键帧和投影保护由业务入口保留。运行时不支持热插拔注册，
  扩展是源码模块开发，并非把“所有功能”声明为已实现。

## 幻灯片项目、布局、搜索与技能

主按钮统一为“复制配置信息给 AI”，XAML、动态赋值、复制反馈与指南同步。配置仍携带同一 URL/KEY，
附 tools/list → get_capabilities → list_skills/get_skill 的发现步骤，不轮换 KEY。

### 工具与真实坐标

- `slides` 模块定义：`YongMuSlideTools`；UI 适配：`MainWindow.McpSlides`；后台持久化：`CanvasMcpSlideService`。
- `list_slide_projects/get_slide_project` 查项目与目录；`create_slide_project/update_slide_project/delete_slide_project` 管理项目。
- `list_slides/get_slide_state/create_slide/update_slide/duplicate_slide/delete_slide/reorder_slides` 管理项目内页面，
  复制保留背景、元素与富文本，副本对称关系重置，不把原元素 id 用作副本伙伴。
- `apply_slide_elements` 原子创建/更新/删除普通文本框，支持位置、大小、字体、字号、颜色、对齐、间距、图层、
  背景、边框与富文本片段。每次最多100操作，每页最多500元素。删除需 confirm=true。仅几何修改保留富文本；
  content 替换清除旧片段，传 richTextSpans 则完整替换片段。片段字体覆盖优先级与原控件一致。
- `preview_slide` 使用脱离主画面的 Canvas + 原 `DraggableTextBox` 控件和字体查找，返回 PNG/源状态哈希，
  未切换主显示、未触发投影、未保存；动态组件/视频/分割页明确报告尚未接入后台预览。静态背景读取失败不伪造成功。
- `open_slide` 显式打开主编辑器，投影/锁定、本地编辑和未保存内容保护保留；后台编辑默认不打开。

**布局单一来源是现有 EditorCanvas/全局 CanvasAspectRatio：16:9 为1600×900，4:3 为960×720。**
项目的 canvasWidth/canvasHeight 为历史元数据，并非实际坐标。接口分开返回两者；不修改项目模型、全局比例策略或旧文件。
原点左上角，X向右、Y向下，WPF DIP；窗口/Viewbox/截图尺寸不替代布局坐标。坐标尺寸进入状态哈希，
比例变化后需重新读取。当前不支持每项目自定义画布大小，调整比例仍由程序现有入口完成。
状态含全部元素样式/富文本与越界/矩形相交提示；相交可能是有意叠层，不是自动美观判定，文字溢出仍检查实际预览。

### 保存、线程与回滚

`CreateYongMuMcpRegistry → slides module → ExecuteCanvasMcpSlideAsync → CanvasMcpSlideService.ExecuteAsync`。
主窗口统一 SemaphoreSlim + Dispatcher 串行；服务每请求创建同一真实数据库路径的独立 CanvasDbContext，
写事务从状态读取前开始；哈希校验、字段白名单、数值/颜色/边界校验、二次本地保护检查、SaveChanges、Commit 在同一事务。
失败/取消释放上下文与事务，不污染主编辑器跟踪实体。项目创建默认一张白色空白页，不切换现场画面。

项目级修改使用 get_slide_project.stateSha256，页面级修改使用 get_slide_state.stateSha256；返回结果从持久化日期字段回读，
避免SQLite秒精度导致下一次哈希立即冲突。未知id、跨项目id、旧哈希、重复操作、非法颜色和越界批次整体失败，非部分提交。
当前项目在本地编辑/未保存/投影/锁定时写入受保护，其他项目继续后台编辑；正在打开的项目/页面删除须先切换对象。
写入后当前项目刷新目录与相关当前页；返回 saved 与 editorSynchronized/refreshError 分开，刷新失败仍明确已保存。
临时预览控件在 finally 清空，不注册主窗口事件；无文件预览缓存、无后台动画或无限撤销历史。

误改恢复依赖修改前状态和新的哈希进行反向编辑；整页需保留时先复制。删除没有自动恢复接口。
代码回退按本次文件差异恢复，不移动整套主源码；不自动升版、安装、提交、推送或发布。

### 全程序业务动作代码化与账号权限

目标是全部按钮背后的业务功能按模块代码化，统一可发现、可理解、可调用；颜色、字体、间距和布局只是示例，
不是接口范围。统一路径为 UI/AI → 同一业务入口 → 相同状态与账号权限检查 → 执行 → 读取/预览核验。
语义接口包含操作说明、结构化参数、目标身份、当前状态、结果和权限要求；不依赖模拟坐标点击。
SKILLS 说明完整模块工作流，不扩大工具权限。本轮接入情况以上述实际目录为准，其他业务模块仍需继续绑定，
未声明全程序所有按钮已完成接入。

`IYongMuMcpModule.RequiredFeature` 声明模块许可；`YongMuMcpToolRegistry.ExecuteAsync` 在处理器执行前
调用当前程序 `IFeatureGate.Check`，每次调用重新检查，未注入权限服务也不执行受保护工具。
slides/text-editor 均要求 `PremiumFeature.Slides`，包括旧文本框工具和只读状态，不留旧入口越权。
无登录、授权到期、设备不符、签名损坏和未开通功能沿用既有 FeatureGateResult 原因与用户提示，
不信任请求参数中的登录标记、KEY 或客户端自称身份。get_capabilities 返回模块所需功能及真实许可状态。
MCP Bearer KEY 是连接凭据，不是功能许可证；只读模块目录、技能说明和免费模块继续可发现。
AI面板、字幕、NDI、歌词、分割和包传输均绑定原功能许可，额外投影/保存保护仍放在原业务入口。

### 模块语义操作与逐操作权限

当前目录为17模块/108工具，实际数量仍以运行时tools/list为准。`get_module_actions(module)`返回模块全部已绑定操作，
含稳定的module/tool id、说明、inputSchema、MCP annotations、requiredFeatures和当前账号授权结果；
客户端直接调用返回的tool。`GetModules`返回actionCount和操作目录入口，不把尚未实现功能加入目录。

`CanvasMcpToolDefinition.RequiredFeatures`是内部许可元数据，标准tools/list不输出该内部字段；
`YongMuMcpToolRegistry.Register`冻结时合并模块RequiredFeature与逐操作RequiredFeatures并去重，
执行前每项重新调用IFeatureGate.Check。项目AI操作要求AiPanel+Slides，字幕NDI要求LiveCaption+Ndi，
投影锁要求Slides。许可服务缺失/抛错时返回authorization_unavailable，模块目录仍可读取。
annotations只是客户端效果说明，不作为权限依据；调用参数和客户端身份不替代账号授权。

| 模块 | 当前操作 | 实际入口与结果 |
|---|---|---|
| media | list_media_folders/list_media_files/get_media_state/open_media/control_media/seek_media/set_media_volume/set_media_play_mode | 已导入库及folder_images查询；HandleFileNodeClickAsync/VideoPlayerManager/ApplyMediaPlayMode；回读实际播放器状态 |
| bible | list_bible_books/get_bible_state/read_bible_passage/search_bible/show_bible_passage/highlight_bible_verse/set_bible_version/set_bible_style | IBibleService只读；ToggleBibleViewAsync/LoadVerseRangeAsync/ApplyBibleVersionAsync/ApplyBibleSettings共用界面入口 |
| projection | get_projection_state/list_projection_screens/set_projection_screen/set_projection_enabled/set_projection_lock | 原Manager.GetMonitorInfo与ScreenSelector；ApplyProjectionEnabled共用按钮；AuthService.CanUseProjection和原目标屏幕策略保留 |
| ndi | get_ndi_state/set_ndi_enabled/set_ndi_auto_start/set_ndi_channel/list_ndi_audio_devices/set_ndi_audio/set_ndi_watermark | 原SetNdiMasterEnabled/Router/音频配置/水印；缺Runtime不自动安装，配置写入不等于对端收到帧 |
| ai-panel | get_ai_panel_state/open_ai_panel/set_ai_project_context | 原OpenAiSubtitlePanel/SetTextProjectAsAiSermonContextAsync；已有会话不自动换项目，等待选传道人，不自动计费或开始采集 |
| caption | get_caption_state/set_caption_enabled/set_caption_ndi/set_caption_style | 原StartLiveCaptionAsync/StopLiveCaption/SetLiveCaptionNdiEnabled/字号字距行距入口；识别配置缺失返回实际未完成状态 |

新模块写操作使用expectedStateSha256与严格布尔confirm=true。`CanvasMcpActionArguments`统一检查哈希、布尔、数值、
枚举和文本长度；`McpSnapshot/McpApplied`统一状态回读，applied=false返回action_incomplete。
媒体进度/NDI连接数/字幕文本等连续变化信息不进入稳定哈希；当前媒体、列表、播放状态、样式和目标身份仍进入。
后台读取不切换主画面，库读取不扫描任意磁盘。画面切换保留本地编辑/未保存、历史锁定、分割及投影保护。
音频与字幕采集须confirm=true；不回显服务KEY。配置沿用原字段逐项保存，非事务，IO失败后重新读取，不声称原子回滚。

`BtnShowBible_Click → ToggleBibleViewAsync`与MCP显示入口共用；`BibleVersionRadio_Click → ApplyBibleVersionAsync`
与MCP切换译本共用索引/字幕识别/渲染；`StartLiveCaption → StartLiveCaptionAsync`使MCP能等待并回读结果，
原事件入口保留。`BtnProjection_Click → ApplyProjectionEnabled`与MCP启停共用，账号投影策略在共用入口再次检查，
关闭不要求重新激活授权。目标屏幕由GetMonitorInfo提供真实主屏标记，不能把ScreenSelector的字符串条目当ScreenInfo。

新增workspace技能随程序集嵌入：[程序模块操作](../../skills/canvas-workspace/SKILL.md)。
歌词库、分割、录制/关键帧/合成及HDP导入导出已有直接接口；设置、主题、通知与其余标准按钮通过统一界面适配调用，
不再按按钮逐个追加MCP工具。自定义鼠标/键盘事件与原生对话框保留原交互，不伪造点击或业务完成。
不自动升版、安装、提交、推送或发布。

### 在线搜索与内置 SKILLS

`assistant` 注册 `list_skills/get_skill`，`online-scores` 注册 `search_online_scores`；`application.get_capabilities` 返回运行时模块、工具名、
真实尺寸、幻灯片许可状态和具体能力标记。`YongMuMcpToolRegistry.GetModules` 是模块目录单一来源。

CanvasMcpOnlineScoreSearch.SearchAsync → GetOnlineScoreClient → ShigebenClient.SearchAsync。query 1–200 字；mode=name/lyrics 分别按歌名或歌词（空格分词）查询诗歌本目录。kind=all/structured/image，limit 1–20，offset 0–200。
全部模式仅补当前页，指定格式时先按歌本合并 GetBookCapabilitiesAsync（并发2、等待预算20秒），按 MatchesKind 筛选后分页。保留上游相关度、曲号、歌本、onlineId 与可空类型。索引未知或失败标 partial，网络失败返回 search_unavailable；不下载谱图、不操作主画面。onlineId 不是本地媒体主键。

内置技能 yongmu/slides/online-scores/workspace/ui-actions 使用正式 csproj EmbeddedResource 随程序集发布，
6.1.8.9 起，CanvasMcpJsonRpcRouter.initialize 的 instructions、YongMuAssistantTools 的目录描述与五份技能共同提示意图选择。未指定范围的“找谱”优先查询诗歌本，明确本地才查已导入文件；歌词片段用 lyrics。大纲、预览、落库和投影分别处理。仅提供客户端引导，不替客户端选择模型或保证语义命中。已通过主程序集 JSON-RPC 初始化与五份技能逐字回读校验。

`get_skill` 只读取白名单资源，不读取任意磁盘路径、不执行脚本、不自动下载安装第三方技能。
本地维护入口：[歌谱技能](../../skills/canvas-mcp/SKILL.md)、[幻灯片技能](../../skills/canvas-slides/SKILL.md)、
[在线搜索技能](../../skills/canvas-online-scores/SKILL.md)。扩展新增模块在 MainWindow.McpModules 装配，
增加技能时同步白名单与嵌入资源；注册仍在初始化后冻结，不支持运行时热插拔。

### 本轮实际验证

#### 全程序统一接入

当前为17模块/108工具；正式程序集嵌入39份界面XAML，仅解析声明，不执行XAML；
其中33份含交互声明，共600项（包含按钮、菜单、参数控件及自定义事件），动态窗口/菜单另按运行时发现。
`get_function_catalog/get_function_coverage/list_app_windows/get_ui_actions/get_ui_control`查询目录和真实状态，
`invoke_ui_action/set_ui_value/get_ui_operation`调用原命令/事件/绑定并读取排队结果，覆盖标准按钮、菜单、文本、
数值、开关与选择控件，不依赖坐标、不反射任意函数、不强制启用禁用控件。账号、凭据与未授权值/选项不返回。

`CanvasMcpUiActionService`以ConditionalWeakTable稳定控件id、WeakReference查目标，只访问本程序窗口；
包含打开的ContextMenu/Popup，沿PlacementTarget继承业务范围。每次操作和延后执行前复核窗口/控件启用、可见、
账号权限与业务上下文SHA；旧id、旧哈希、关闭窗口、授权撤销、取消均保持原控件。
`ApplyPremiumMenuItemState/ApplyPremiumButtonState`在原权限入口附可信功能元数据，NDI和项目树菜单根节点同样附元数据；
动态匿名菜单不靠标签猜权限。元数据由源码设置，客户端参数和set_ui_value不支持修改权限属性。

按钮/菜单调用原Click与Command，Toggle/Selector/Slider/TextBox使用原事件和绑定；
操作记录最多64条/10分钟。queued/dispatched及valueApplied不是保存/播放/设备成功，businessCompletionVerified=false，
客户端须回读业务状态或预览；原账号窗口、文件选择器和自定义鼠标/键盘事件不伪装成自动完成。

新增`MainWindow.McpCompletion`：歌词库管理/当前编辑与保存，录制/播放/暂停/合成/关键帧，当前分割，HDP包传输。
原事件头整理为可等待Task入口，未复制实现；SlideImportManager/SlideExportManager增加明确路径的可选参数，
默认保留原文件选择流程与DTO映射。显式导出路径不覆盖已有文件，原导出也改为原子Move替代删除再移动；
导入分资源目录仅在真实资源提取时创建，不为纯文字包留下空目录。

主工程构建0错误/2条既有DPI警告；174项内存检查通过，覆盖真实隐藏WPF控件、原Click+Command、参数与绑定、
动态菜单、凭据/未授权值隐藏、禁用/隐藏/只读、上下文冲突、延期执行权限撤销、取消、
16模块目录与全部工具必需字段、双许可及真实本机HTTP Bearer链。HDP实际导出/导入往返和已有文件保持已验证。
检查使用合成控件与内存SQLite，不操作用户程序或数据库，不证明客户设备、真实识别、付费AI或投影/NDI对端已通过。
本轮测试包`obj/mcp-completion-package.hdp`850字节，以及PowerShell运行目录下1个空slide-assets目录，
清理请求被执行工具阻止，仍保留；未创建测试工程/脚本/源码副本，不升版、安装或发布。

#### 本机模式验证

主工程 `dotnet build D:/img/Canvas/ImageColorChanger.csproj --no-restore -v:minimal` 成功，0错误/2条既有WFAC010警告，正式资源打包成功。
主连接链：`MainWindow.ShowCanvasMcpConnectionWindow → YongMuMcpHost.Start() → CanvasMcpServerOptions.CreateLocal → CanvasMcpLocalServer.Start → CanvasMcpConnectionStore.RememberEndpoint`。
保存端口或显式环境端口为单一来源；创建选项验证非零端口，绑定回环；监听失败释放候选服务，保存失败也停止候选监听。
成功后才发布 `_server/_accessToken`，普通停用只释放监听，显式 KEY 重置先写新 KEY 再停用。默认新配置为回环/8765，旧私网配置启动时原位迁移。

在主构建程序集上用内存编译检查通过28项及实际HTTP网络检查：独立DPAPI配置、旧私网读取、只监听回环、端口/KEY迁移、
复制配置、无Bearer/错误Origin/外部Host校验、localhost Host、普通重启、端口占用无随机回退、零端口报错、显式重置与无参Start。
实际连接窗口离屏渲染840×600及760×520，网卡选择已移除、本机字段只读、无网卡可启用，地址与复制按钮显示完整；已检查最小尺寸图。
独立测试配置为 `obj/mcp-loopback-test.dat`，358字节，不读写生产KEY；不是测试工程或保存的测试脚本。测试后保留于标准obj，未重试先前被工具阻止的删除路径。
客户已安装程序、第三方AI客户端、真实断网/换网及设备未运行验收；源代码固定回环不依赖网卡，本机检查与客户端端到端验收分开记录。
回滚只恢复本机绑定、无参Start及窗口连接模式的对应差异，同步文档；保留此前模块功能和未提交工作。旧客户端URL与监听端点须同步，KEY不因连接模式回滚重置。

#### 前阶段验证记录

模块扩展后主工程再次构建成功，0错误/2条既有WFAC010警告；资源打包正常。
138项工作台内存检查通过：11模块/77工具目录、定义与必需参数、逐操作权限合并/撤销/缺服务、
严格参数、状态哈希、标准JSON-RPC、真实本机HTTP Bearer与功能许可链；HTTP业务处理器使用内存stub，
不等于主窗口业务已实测。旧幻灯片36项主程序集检查重新通过。未新增测试工程或脚本，workspace检查无文件产物。
媒体打开/播放、圣经视图/译本/样式、双屏投影、NDI对端与音频设备、AI面板等待流程和字幕识别尚待实际应用验收；
未启动用户安装程序执行这些动作，也未使用生产账号凭据。

- 主工程 `dotnet build D:/img/Canvas/ImageColorChanger.csproj --no-restore -v:minimal` 成功，0错误；
  保留既有手动DPI机制，2条WFAC010警告未处理。正式PackResources正常执行。
- 在主构建程序集上进行36项内存编译检查（PowerShell .NET11加载net8程序集，非独立测试工程）：
  项目/页面创建、重命名、复制与排序、富文本保留/清除/null继承、哈希冲突、跨页id、批次回滚、
  真实尺寸与比例冲突、二次写保护、删除确认/级联、每次账号许可检查、授权失效/未注入服务阻断、
  3个嵌入技能与工具名称唯一性均通过。临时数据库仅位于标准obj，不接触用户数据库。
  验证数据库 `obj/mcp-inline-check.db` 为372736字节；清理请求被执行工具阻止，文件仍保留，未报清理成功。
- 模块改版验证：主工程构建 0 错误、2 条既有 WFAC010；遍历 108 项检查所属模块停用后目录隐藏与直接调用阻断，另验空选择、启停持久化、端口冲突与重置。WPF 默认/最小尺寸离屏检查与勾选回滚通过。
- 诗歌本模拟响应验证歌名 GET、歌词 POST、格式筛选、分页、索引失败和无效参数；未做真实在线查询。
- 完整MCP网络往返、主编辑器刷新/后台预览视觉、真实投影设备、客户登录端到端及第三方AI连接未验收；
  不将模块检查和离屏窗口检查等同于这些验收。不升版、不安装、不提交、不推送、不发布。

客户指南覆盖连接与验证、功能模块、按歌名/歌词搜歌谱、创作示例、常见问题与 KEY 重置。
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
