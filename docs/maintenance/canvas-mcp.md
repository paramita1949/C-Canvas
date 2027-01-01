# yongmu MCP · 统一程序接口

## 用户入口

1. 登录当前账号后进入 文件 → MCP；未登录时隐藏入口，授权未就绪时置灰，可用模块按账号许可开放。
2. 连接页显示127.0.0.1和当前活跃私网IPv4地址，只有启停和复制配置；没有模式、网卡选择或手填地址。启用时同时监听这些精确地址，下次启动重新枚举。
3. 默认地址 http://127.0.0.1:8765/mcp，已有端口保留。一键复制标准mcpServers.yongmu（只有url）和endpoint_candidates；本机、局域网均免KEY，不复制Authorization。旧客户端保留旧请求头也不影响连接。
4. 点“停用”或退出主程序停止监听；关闭连接窗口不停止服务。已移除KEY管理和重置流程。退出登录停止调用，切换账号清除自动启用并需重新启用。

顶部仅连接、功能模块、使用说明。使用说明采用窗口局部16DIP高对比滚动条，滚动块最小32DIP；PART_ContentHost.ScrollChanged按真实ViewportWidth同步FlowDocument.PageWidth，支持拖动、滚轮和键盘翻页。
客户离线页：[MCP 使用说明](../usage/canvas-mcp.html)。

## 无令牌设置与旧配置迁移

CanvasMcpConnectionStore的新记录为 %LOCALAPPDATA%/CanvasCast/Automation/mcp-settings.json，Version=2；只保存EnabledOnStartup、EnabledModules、OwnerId/IdentityId摘要、Address和Port，不存令牌，不使用DPAPI写入。
首次默认停用；缺失模块白名单用默认，空数组全部关闭。进程间命名互斥和临时文件原子替换保持；成功监听后才RememberEndpoint，写失败释放全部监听。
新JSON不存在时读取旧mcp-connection.dat，通过Core.CurrentUserDataProtection.TryUnprotect调用Windows DPAPI迁移Version=1：保留端口、模块、启用偏好和账号摘要，忽略AccessToken，写新JSON且保留旧文件。无效旧密文返回失败，不触发CryptographicException；默认停用、原件保留，用户正常启用即可建立新设置。新JSON已存在后不再读取旧DPAPI文件。新JSON损坏或IO失败明确报错，不静默覆盖。
账号变化只清除自动启用与旧会话，不生成或轮换KEY。新设置非功能许可证，功能权限仍由运行时登录会话及签名许可逐次决定。
CurrentUserDataProtection.TryUnprotect同时供在线歌谱类型、线路、下载地址、设备缓存及开屏缓存读取；可重建缓存解密失败沿用原空缓存回退，设备缓存失败保持明确报错、不自动重新登记。此变更不改这些缓存的加密写入和原验证。

### 直接地址展示与监听

MainWindow.UpdateCanvasMcpState/ShowCanvasMcpConnectionWindow → Host.ConnectionAddresses → 当前127.0.0.1及活跃私网IPv4；停用时按保存端口展示，运行时只列仍存在且已监听的地址。
Host.StartCore → BindAccount → CurrentAddresses去重 → CanvasMcpLocalServer.Start → 同端口并行精确监听 → RememberEndpoint → 发布_server。任一失败释放监听，不绑定0.0.0.0，不改防火墙，不换随机端口；共享16个活跃客户槽，空闲地址不占配额。
HandleClientAsync → ReadRequestAsync：真实LocalEndPoint校验Host，存在Origin时校验同源 → RequireAccount → 请求长度和正文 → RouteAsync → 再次RequireAccount → 响应。所有本机与局域网端点都不检查Authorization，没有令牌401/认证日志分支；保留账号403、Host/Origin403、大小限制及会话取消。
Host.CreateConnectionText → mcpServers.yongmu和endpoint_candidates（只有URL，无headers），AI按客户端位置选用。网络地址变化后重新启用；不同电脑及子网仍需路由和防火墙可达。
提前Host/Origin/账号错误经WriteHttpErrorAsync → FinishErrorResponse发送完整错误并限量丢弃已到达正文，避免Windows关闭连接截断403；无等待或正文解析。
本节为当前源码规则。后文日期化验收中出现KEY/Bearer/DPAPI连接记录的内容为旧版证据，不代表当前连接行为。

### 功能模块

YongMuMcpToolRegistry.Options 维护用户名称和默认值，工具数从已注册的模块生成。常规、技能、在线搜歌谱、码谱、幻灯片、文本、歌词、媒体库、圣经默认勾选（当前9个模块、112个工具，需通过登录及许可校验）；其他按需开放。
功能模块页固定为左右两栏：左侧48DIP高的功能行，功能名是独立按钮，右侧52×44DIP点击区内为44×26DIP胶囊开关；右栏只提供“可以这样对AI说”的客户示例及复制按钮。删除顶部标题/数量/操作提示块、底部常驻提示与保存成功反馈，不显示工程工具说明或操作数量。两侧独立纵向滚动，760/840/1100宽均保持双栏。ModuleName_Click/ModuleList_SelectionChanged只浏览示例，Module_Click无需预选一次点击即保存，失败恢复开关；必要错误保留。SetModules保留所选ID，空目录显示空状态，未授权开关置灰并显示原因。
CanvasMcpGuide.GetModuleExamples按固定模块ID返回Topic/Prompt，为全部17模块提供自然语言请求；静态示例不执行调用、不授予权限，不使用ModuleOption.Operations。CopyModuleExample_Click只复制Prompt，按钮短暂显示“已复制”后恢复，不新增底部提示。ModuleOption原数量/注册定义仍供内部目录使用，不在客户模块页展示。设计复用UI Skills MCP读取的UI/UX Pro Max与当前WPF主题，不引入新框架。
Module_Click → SaveModuleSelection → SaveModules 写入成功后 SetEnabledModules 替换只读快照并清空最近结果。写入失败回滚勾选。工具发现、模块目录、操作详情和 ExecuteAsync 均按快照过滤，直接调用已停用工具返回 module_disabled。客户端需刷新工具列表；进行中的业务不会回滚。
界面操作排除 MCP 设置窗口；通用点击和赋值按目标模块及许可开放，不要求全选；延后调度前复核原请求会话和实际控件归属。勾选不代替账号许可，不启动投影或设备。

复制信息中的mcpServers.yongmu.url适用于支持此格式的客户端；Codex只填写url，本机和局域网都不设置Authorization：

```toml
[mcp_servers.yongmu]
url = "http://127.0.0.1:8765/mcp"
```

连接配置只有URL，不携带访问令牌。服务只绑定127.0.0.1及当前枚举的本机私网地址，不绑定0.0.0.0、IPv6或公网；同机客户端用127，另一台电脑用可达私网URL。程序不自动改防火墙，不同子网需路由互通。实际端口以复制配置为准；CANVAS_MCP_PORT显式覆盖端口，为1–65535，非法或占用明确失败。
CreateLocal/CreateLan保留底层兼容入口，不再读取KEY；主窗口使用YongMuMcpHost.Start。兼容读取器保留CANVAS_MCP_ENABLED和CANVAS_MCP_PORT，不再读取CANVAS_MCP_TOKEN，主窗口不据环境变量跳过账号检查。

## 网络和安全边界

- 本机回环只供同一电脑上的 MCP 客户端访问；远程 / 云端 AI 需通过本机客户端或代理连接。复制地址到聊天并不建立连接。
- 当前连接使用本机和精确私网地址HTTP，不开放公网监听，不自动安装客户端或远程中继。在线搜索仍依赖主程序的外网连接。
- 所有端点均检查 Host、Origin（如存在）及当前账号；不使用Bearer令牌。
- 请求头最多 32 KiB、请求体最多 4 MiB，每连接最多 2 分钟，同时最多处理 16 个连接；工具串行进入 UI 线程。
- 不自动添加防火墙规则；本机连接仍使用当前账号授权 / 许可，无令牌连接不改变付费模块许可。
- 关闭服务会取消连接并停止接收新请求；已经进入主程序保存流程的操作可能已提交，不等于撤销已完成编辑。

## 本轮验证与回滚

主工程执行dotnet build D:/img/Canvas/ImageColorChanger.csproj --no-restore -c Release -v minimal：0错误、2条既有WFAC010。主构建程序集内存检查55项通过：真实回环/本机私网无KEY与旧头部兼容、Host/Origin/账号退出403、health/tools、Host生命周期与纯URL复制、旧DPAPI/坏密文/无效新JSON、模块/端口/账号迁移、旧原件保持、停用和自动恢复偏好；坏数据用例CryptographicException=0。
主程序集独立STA窗口14项检查通过；默认840×600和最小760×520的连接/说明真实样式PNG已目视核对，三页导航、无KEY控件及复制启用态正常。PNG存Codex指定visualizations目录，不在主仓库。
本机私网验证是同一电脑访问其私网地址，不等于另一台电脑、跨子网、防火墙或第三方AI客户端已验收。未读取生产账号/设置，未安装、升版、提交、推送或发布；运行中的旧程序行为不由本次构建改变。
回滚按当前Git差异恢复本轮Host/Store/Server/Options/UI及共享DPAPI读取变更，保留其他并行修改与用户数据；旧mcp-connection.dat保持原位，不删除mcp-settings.json或用户配置。旧版本仍读旧DPAPI记录，迁移后新偏好不会自动写回旧记录，需在旧版重新设置。
清理：两种独立obj验证配置由finally删除，不保留测试脚本或测试工程；主构建复用标准bin/obj，未建第二套输出或历史目录。已有bin/McpVerification、用户资料、generated-images及其他未提交改动保持不动。

## 协议与当前功能

HTTP 端点 `/mcp` 提供无会话 Streamable HTTP：initialize、ping、tools/list、tools/call；
通知返回 HTTP 202 空响应；不提供 SSE 推送，GET /mcp 返回 405。
辅助端点 `/mcp/health`、`/mcp/tools`、`/mcp/tools/call` 同样免令牌，保留账号与Host/Origin检查。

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

- `YongMuMcpHost`：本机/私网监听生命周期、固定端口、无令牌设置与复制配置信息给 AI；无 WPF 或业务模块依赖。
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

### 完整幻灯片能力映射与持续接入

- `application.get_slide_capabilities` → `CanvasMcpSlideCapabilityCatalog.Read/Summary` → 当前 `YongMuMcpToolRegistry`。
  按项目、页面、元素、文字、富文本、外观、主题版式、背景、视频、分割、通知、对称、经文、动画、播放、关键帧、投影、预览、传输、批量及占位业务建立稳定功能 id。
- 每项读取真实工具定义，沿 `inputSchema.properties/items` 核对字段路径；工具未注册或字段缺失标为 `pending-interface`，
  时钟/倒计时标为 `product-placeholder`，这些台账项不加入 `tools/list`，不生成伪处理器。
- `FindToolDefinition/GetRegisteredToolDefinitions/GetToolModule/IsToolEnabled/GetToolAccess` 是注册表的只读发现入口，
  真实定义仍与处理器一一绑定，模块过滤及逐调用账号检查保持原机制。
- `get_capabilities.discovery.slideCapabilitiesTool` 指向完整目录；`get_function_coverage.slideBusinessCoverage` 复用同一 Summary，
  旧界面声明、标准控件、用户交互等字段保留。注册/字段支持、模块启用、业务结果核验分别统计，`businessCompletionVerified=false`。
- Summary 返回 `unmappedDeclarations` 和 `uncataloguedTools`，后续新增按钮、动态业务和工具需回查映射。
  窗口拖动、滚动、选择等界面行为不等同于独立业务；静态声明只作入口证据，运行中的 id 与状态另读 `get_ui_actions`。
- 台账不调用写接口、不扫描客户磁盘、不启动设备；主程序原本的当前编辑/未保存/投影保护保持。
  全局比例不是项目历史 canvasWidth/canvasHeight，后台保存、当前编辑器同步、现场显示分别返回。
- 后续入口：制作与完整样式 → 通知/媒体/分割 → 经文/播放/投影 → 动态预览/跨页批量/有限撤回。
  已有工具先完善，不按聊天重复登记；界面占位先落实业务，不宣称已接入。

### 已接入的幻灯片业务功能

当前完整目录为17模块/159工具，其中slides包含57个直接工具（36个制作/读取、18个现场控制、3个扩展预览）；默认9模块112工具。
get_slide_capabilities按21组/105项映射：103项具备对应注册和所需字段，2项是原产品时钟/倒计时占位按钮，原程序尚无其业务实现。
此统计证明接口映射，不把目录、语义调用或构建作为业务与设备完成证据；未映射UI交互继续保留在审计结果。

| 业务 | 直接入口与契约 |
|---|---|
| 项目及页面 | 项目库状态、创建/重命名/删除/复制/排序；页面状态、指定位置新增/复制/跨项目复制/排序/删除/打开/保存/关闭；跨项目复制核对源页及目标项目双哈希 |
| 元素及样式 | 完整元素批次和富文本v2，UTF16范围样式、完整元素复制、对称创建/更新/解除；保留正文、范围外样式与配对身份，组件使用专用入口 |
| 边框线型 | get/set_slide_border_line_style复用原控件Solid/Dashed/Dotted/DashDot/LongDash；原功能为现场状态，明确saved=false，不冒充HDP持久化字段 |
| 背景及通知 | 图片/视频替换/清除、图片批量转页、纯色/渐变、循环/音量；通知创建/配置/删除、启停/投影显隐与状态，UI/AI共用定位及运行服务 |
| 主题及分割 | 字体目录、全局16:9/4:3、Dark/Light新建默认、动画、五种正式版式；各分区图片路径/素材/清空/Fill/Uniform/FitTop与当前状态 |
| 经文 | insert_slide_bible固定项目页一次事务插入，复用原BuildElements；get/set_bible_insert_style覆盖原配置及auto_hide_navigation；control_slide_bible_popup显示/隐藏 |
| 播放及输出 | 当前背景视频真实生命周期与播放/暂停/定位/停止；录制、合成、次数/速度/总时长、关键帧和脚本；投影开关/屏幕/锁定/刷新/输出模式、NDI共享模块 |
| 草稿及跨页 | apply_slide_project_changes同项目跨页一次事务；preview_slide_edit只保存内存草稿，commit_slide_edit重新核对源页；get_slide_edit_history及undo_slide_edit提供有限撤回 |
| 预览及传输 | preview_slide、preview_slide_at_time、preview_slide_project统一原文本框/分割/通知渲染；HDP导入导出沿用原映射和兼容默认值 |

一次编辑冻结实际画布尺寸，源哈希、修改校验和结果采用同一上下文；草稿保存Width/Height，比例变化后提交报冲突。
草稿最多4份/30分钟/32MiB，历史最多32份/30分钟/64MiB；身份变化丢弃服务实例，成功提交支持同身份同请求有限重放。
撤回要求当前项目哈希与该事务提交后完全一致；项目创建/删除、库排序、整项目复制不纳入撤回，后续编辑会阻断旧撤回。
撤回会删除当前打开页时先保护，恢复前核对资源、配对及实体身份，成功消费记录，不生成隐式redo。

版式替换正式业务入口在事务内核对完整页哈希，保存与提交前复核原请求身份、目标、取消及本地/投影保护；不只比较元素ID集合。
经文样式原始值、有效配置和哈希来自同一快照；经文提交后回读失败返回insert_readback_incomplete，并保留saved=true和真实元素ID，客户端先核验，避免重复插入。
预览使用detached控件和独立视频播放器，不切换/保存主画布、不控制现场播放器。
多页每批1–8页，JSON-RPC每页返回真实PNG image块与源/渲染哈希；45秒为协作式取消，图片限制128MiB/32M像素。
视频与现场一样UniformToFill；VideoPlayerPositionSeconds只表示播放器位置，VideoFrameTimeSeconds=null、VideoFrameVerified=false，WPF尚无已解码帧PTS证据。
预览、保存、编辑器同步、现场播放及设备显示分别返回，不相互冒充。

### 整份制作、文字质量与自动保存缩略图

- 指定项目优先：create_slide_project及create_slide_deck事务内搜索同名，唯一同名复用；create_slide_deck支持真实projectId，ID不存在或与name不一致即失败，不另建其他项目。多个同名返回真实ID供选择，不猜测、合并或删除客户项目。整份pages为1–100页，不另加空白第一页，不将用户指定项目名改成内容标题。
- 旧页处理：existingSlides默认append，保留旧页后追加；preserve只返回原项目，constructionApplied=false；replace须最新expectedStateSha256、confirmReplace=true和稳定requestId，replaceSlideIds可指定部分旧页，省略则全部。新页从第一张替换页的位置插入，其余页身份及相对顺序保留；当前打开页删除保护，失败或取消事务回滚。向已有项目追加同样需要最新hash和稳定requestId，UI按reused&&constructionApplied执行真实收尾。
- 制作幂等：现有settings表保存mcp.slides.production.+SHA256(owner,requestId)回执，与页面同一事务提交；当前账号OwnerId隔离，24小时、最多128条，同参数跨服务重启返回已有结果、不重复追加。相同ID不同内容、已删除目标/制作页、过期回执均失败并要求读取原项目，不自动重建。不同requestId是新任务，不再把复用误称为未制作。未改HDP字段或数据库模型。
- 导航重复根因另行修复：LoadTextProjectsToTreeAsync原先反复追加根节点。现调用TextProjectTreeSynchronizer.Synchronize按项目ID更新，仅替换TextProject节点；同ID保留已选中实例，真实同名不同ID继续保留，其它模块不动。后台写入后的导航刷新等待当前load token，不用删除数据库项目修正UI重复。
- CanvasMcpSlideService.Production调用SlideLayoutQualityService，使用与预览相同的原DraggableTextBox字体/富文本测量ExtentHeight与ViewportHeight，包含原内边距、段落行高和换行。发现text_overflow/text_overlap/out_of_bounds/empty_slide/text_budget，标题按字号估高的旧方法不再作为完成依据。
- Fit保持全文，优先增加高度并在12DIP间隔下顺排横向相交的正文；底部页码可上移到空白区，必要时等比缩小普通及显式片段字号。minimumFontSize默认24（12–72），单框测量预算8192字；仍放不下时拆页，完整制作/收尾事务不提交。通知/镜像等独立组件不强制改成普通正文，版式主观质量仍需预览。
- validate_slide_project只读返回全项目实测质量和项目哈希。finalize_slide_project以项目哈希核对，默认repairLayout=true，一次事务修正并保存全部页，可被有限撤回记录；不会跨项目覆盖。
- ExecuteCanvasMcpSlideAsync在后台制作写入提交后调用FinishMcpSlideWriteAsync → CanvasMcpSlideFinalizationService → 读取持久化页/实测质量 → 原统一PNG渲染 → 再读源hash和账号 → TextEditorThumbnailService.SaveThumbnailBitmap。新增/修改页自动更新该页，整份制作与收尾更新全部页；不切换主画面取缩略图。
- 缩略图沿用正式Thumbnails/slide_ID.png，原子临时文件替换；16:9为320×180，4:3为320×240，不独立压伸宽高。读取器原本无全局路径缓存，刷新列表重新解码新图。文件失败不回滚已提交数据库，明确saved=true、completed=false、pendingSlideIds，重试原项目收尾，不新建替代项目。
- productionComplete只在真实保存、质量通过、全部缩略图写入及目标编辑器刷新无错误后为true。后台saved不等于制作完成，AI的initialize与slides技能已要求整份创建及最后收尾/预览。现场控制工具修改后同样finalize；当前窗口文本兼容工具先由AI调用save_text_editor_state，再读取项目hash收尾。
- 原SaveOrchestrator在请求缩略图而返回null时不再报告Succeeded=true，保留TextElementsSaved/AdditionalStateSaved事实。MCP兼容保存成功后核对原项目/页与内容revision才清除绿色未保存标记并刷新缩略图；期间新编辑保留绿色，不清除用户更新。
- 本次截图按文字和几何制作了独立反例，不操作截图所示客户项目。50高/60字号标题实测需122高，修正后124高；正文实测约100.4高并调整遮盖，多行正文约201.2高。主原生PNG已目视检查标题完整、正文不相互遮盖，属于独立反例验收，不宣称客户旧页已自动修复。

### 当前验证与恢复边界

主源码在主工程构建；验证只使用主程序集、独立obj内SQLite/DPAPI、合成会话与自签名测试许可、离屏WPF控件及本机HTTP，不操作生产账号/数据库/KEY。
代码回退按本次文件差异恢复，保留此前未提交工作；未升版、安装、提交、推送或发布。实际验证数量与结果见下方当前验证章节。

### 工具与真实坐标

- `slides` 模块定义：`YongMuSlideTools`；UI 适配：`MainWindow.McpSlides`；后台持久化：`CanvasMcpSlideService`。
- `list_slide_projects/get_slide_project` 查项目与目录；`create_slide_project/update_slide_project/delete_slide_project` 管理项目。
- `list_slides/get_slide_state/create_slide/update_slide/duplicate_slide/delete_slide/reorder_slides` 管理项目内页面，
  复制保留背景、元素与富文本，副本对称关系重置，不把原元素 id 用作副本伙伴。
- `apply_slide_elements` 原子创建/更新/删除普通文本框，支持位置、大小、字体、字号、颜色、对齐、间距、图层、
  背景、边框与富文本片段。每次最多100操作，每页最多500元素。删除需 confirm=true。仅几何修改保留富文本；
  content 替换清除旧片段，传 richTextSpans 则完整替换片段。片段字体覆盖优先级与原控件一致。
- `preview_slide` 使用脱离主画面的 Canvas + 原 `DraggableTextBox` 控件和字体查找，返回 PNG/源状态哈希，
  未切换主显示、未触发投影、未保存；通知/视频/分割统一后台预览；视频精确PTS仍未验证。静态背景读取失败不伪造成功。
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
临时预览控件在finally清空，独立视频播放器finally关闭；不注册主窗口事件、不存文件缓存，草稿和历史有明确身份、期限和内存预算。

有限撤回使用get_slide_edit_history/undo_slide_edit；项目删除等未纳入历史的操作保留原确认及保护，必要时先导出或复制。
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
MCP已移除连接KEY，不改变功能许可证检查；登录会话和签名许可主体检查通过后，已开放的只读模块目录、技能说明和免费模块可发现。
AI面板、字幕、NDI、歌词、分割和包传输均绑定原功能许可，额外投影/保存保护仍放在原业务入口。

### 模块语义操作与逐操作权限

当前目录为17模块/159工具，实际数量仍以运行时tools/list为准。`get_module_actions(module)`返回模块全部已绑定操作，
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

主工程命令：dotnet build ImageColorChanger.csproj --no-restore -v:minimal -p:OutDir=D:/img/Canvas/bin/McpVerification/；0错误，完整编译2条既有WFAC010 DPI警告，最后资源增量构建1条；正式PackResources成功。输出位于标准bin，不覆盖Debug程序。验证后清理被工具阻止，保留bin/McpVerification，不换方式删除。
本次客户模块界面修正：主工程完整编译0错误、2条既有WFAC010警告；主程序集内存WPF检查88项通过，包括全部17模块的自然语言示例、无工程/数量/顶部底部堆叠文案、功能名与胶囊开关独立、未预选开关一次点击仅保存一次、保存失败恢复、未授权/空目录、复制仅输出Prompt及按钮临时反馈、默认/最小/宽窗口、独立滚动及说明正文宽度。复制检查临时使用并恢复原剪贴板，未操作客户项目数据或账号。默认/最小PNG已目视核对。
前阶段329项断言通过（基线95、扩展数据与经文39、认证与HTTP43、真实预览10、合成UI授权13、整份制作与收尾34、指定项目与旧页35、旧模块UI/滚动与导航60）；旧模块操作清单UI已被本次客户示例界面替代，不用旧60项证明当前交互。未新增测试工程/测试脚本。

- 基线：159定义、默认112工具、17模块逐个过滤、21组105能力/103直接映射；字体/颜色/阴影/富文本/通知和原版式事务回读、跟踪隔离及异常回滚。
- 指定项目与旧页：唯一同名复用并实际追加、ID/name一致性、多重同名、hash和requestId必需、preserve不写、全量及部分replace确认/顺序/归属/当前打开页保护、失败整笔回滚、跨服务重启幂等及账号隔离。
- 当前模块界面与导航88项：自然语言示例及复制、胶囊开关/名称独立、无数量与常驻提示、单次点击与失败恢复、未授权/空目录、默认840与最小760及1100宽双栏、独立滚动、说明真实视口宽度/到底回首页/PageDown/主题变化；导航重复刷新不累加、选中实例保留及真实同名不同ID保留。无客户数据库迁移。
- 整份制作与收尾：截图式标题裁切/正文遮盖实测和修正、富文本字号覆盖、底部页码空间、空页、全文保留、两页一次保存无额外空页、同请求/变更请求/重启同名复用、失败创建无残项目；全部缩略图自动生成、4:3比例、授权/源hash变化/取消时保留旧缩略图与准确pending列表、缩略图失败不删除已保存项目、原保存编排不虚报成功。
- 新数据：项目复制/排序、指定位置页面、跨项目双哈希复制、元素配对复制、UTF16范围/代理对保护、跨页冲突整体回滚、草稿未保存/上下文冲突/提交与重放、账号历史隔离、图片转页、有限撤回；经文真实事务与v2片段、落盘后许可撤销回滚、提交成功后回读失败保留保存事实。
- 授权：默认关闭、未登录空目录与猜名调用不进处理器、许可撤销、旧SessionId不进处理器、运行中结果隔离；自生成ES256签名、主体不符/过期/签名篡改/旧快照绑定缺失；原AuthService响应身份复核的旧成功/失败模拟，不触发真实登录网络或凭据持久化。
- 连接：独立DPAPI账号绑定及A→B→A旧KEY失效、同账号稳定；真实回环HTTP合法请求、错误Bearer、有效KEY但账号退出、重复Authorization头；多页协议返回两个真实image/png块。异常HTTP测试只读取响应头，因提前权限失败未消费请求体时连接关闭，不把拒绝连接当成业务调用。
- UI：离屏合成窗口中application/ui-actions开启而scores关闭时编辑项隐藏；原程序集编辑按钮声明归属scores；未知匿名控件/密码控件隐藏，延迟模块撤销及账号切换都不Click，合法目标原Click执行；不要求全选无关模块。
- 预览：实际WPF文字PNG（839深色像素）、背景图片/分区图片、通知多位置和time0/time5 PNG变化（926红色像素）、取消/素材失败；独立本地视频0.5秒捕获成功，仍返回VideoFrameVerified=false及无PTS。发现并修复detached原控件位移未提交Arrange的问题，临时Transform/BitmapCache在finally恢复。

未验证：客户主窗口完整登录/配置/编辑器同步端到端、第三方AI客户端、实机通知完整边界回绕、所有视频编码/长期释放、投影/NDI对端及音频设备、HDP本批往返；以前阶段的结果不替代本轮验收。
本轮只修改主源码并构建，未安装或重启客户运行程序、未升版/提交/推送/发布。后续在本次构建做主窗口与设备验收。

前一阶段独立DPAPI测试记录和小视频曾核对删除；本次复用独立数据库并重新生成媒体及缩略图验证，清理请求被执行工具阻止，9个新验证文件合计62143字节保留在标准obj。前阶段8个GUID验证文件现合计1171329字节，继续保留；不重试删除、不改方式移归档。未新增工程、测试脚本、源码副本或归档目录。

以下是前阶段验证记录，保留其原证据，不作为新增功能已验收的依据。

#### 全程序统一接入

此前基线为17模块/108工具，当前扩展为17模块/129工具；正式程序集嵌入39份界面XAML，仅解析声明，不执行XAML；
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

### MCP 认证隔离与验证入口

- AuthService.GetAuthenticationState 在认证状态锁内读取认证标志、完整性、账号、revision 和签名主体。心跳、刷新、通知请求以 CaptureAuthRequest 冻结请求身份；ApplyAuthRequest 在同一锁内复核后才应用成功响应、失败退出或离线失效处理。认证事件在释放状态锁后通知，登录完成无需等待凭证落盘才撤销旧 MCP 会话。
- 凭证快照在认证锁内整体捕获，再取得存储信号量并检查 revision；退出清理持有认证锁时不会与存储写入产生反向锁序。许可先验签并核对 Valid/Grace，再落盘和更新主体；旧快照字段缺失仍按原登录加载策略处理，MCP 等待刷新绑定。
- CanvasMcpToolCall.SessionId/LifetimeCancellation 是服务器内部字段，JSON 参数不参与身份选择。Host 的监听回调冻结监听会话；Control 在 gate、Dispatcher 前后，Registry 在处理器前后复核原 SessionId、取消、模块及功能许可。RequireCallAccess(call, ct) 是显式复核入口，RequireCurrentCallAccess() 是随 async 流动的处理器上下文入口，业务在内部 await 后及落盘/设备副作用前可调用它；主程序CheckCanvasMcpSlideWrite已接入原请求复核钩子，后台服务每次写入/提交调用它；预览及现场控制同样复核。
- UI operation 保存原请求 SessionId，使用连接生命周期令牌而非响应完成即释放的临时链接令牌；真正点击/赋值前后再次复核工具和目标模块许可。RequiredModule 附加属性提供明确业务归属，运行时及内嵌声明目录共用；主码谱工具栏归属 scores，编辑按钮有稳定名称，未命名且无模块声明的写控件关闭。
- 认证账号名仅以摘要写入无令牌JSON的IdentityId；账号变化清除旧OwnerId和自动启用并停用旧会话，即使新账号尚未启用MCP或许可尚未就绪。同账号重启保留端口/模块偏好；签名主体变化仍执行BindAccount并清除自动启用，不轮换连接KEY。
- 源码修复后，主程序集已验证会话、真实签名、HTTP和独立数据；未启动用户程序或访问真实账号/KEY。验收路径：旧账号成功/失败心跳迟到、原请求跨 Dispatcher 切换会话、ui-actions 与 application 开启而 scores 关闭、只开放目标模块、排队后停用/重置 KEY、A→B 不启用→A、同账号重启、异步期间撤销功能许可。

本地反编译可查看和修改客户端逻辑。隐藏菜单、加密连接配置及混淆只增加分析成本；功能许可由服务端签名授予并逐请求核对会话，本轮未执行新的保护打包。对被修改的高权限本地客户端，不承诺绝对阻断。
