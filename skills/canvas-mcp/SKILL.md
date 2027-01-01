---
name: yongmu
description: 区分找谱、查本地曲库、照图制谱与编辑已有歌谱；按用户意图选择咏慕投影工具，先核对目标，再预览或保存。
---

# yongmu MCP 控制

## 先听懂用户说的“谱”

先看当前工具列表。已连接就直接处理，不重复介绍配置，不要求用户填写工具名、ID、哈希或 JSON。

| 用户的说法 | 首个动作 | 到哪里为止 |
|---|---|---|
| “找一下《曲名》的谱”“有这首的图片谱吗” | 读取 online-scores 技能，用 search_online_scores 查诗歌本 | 列版本，不创作、不打开 |
| “我只记得几句歌词，帮我找谱” | 将用户给出的片段作歌词查询，不猜歌名 | 标明匹配的歌本、曲号和格式 |
| “在我的文件夹里找”“之前导入的那首” | 本地码谱用 list_structured_scores；普通图片用 list_media_files | 只查指定范围，不把本地文件内容发往外部 |
| “把这张谱做成可编辑的”“按这张图新建” | 使用用户提供的图片和目标文件夹，走下方新建流程 | 先预览；用户只要看看时不保存 |
| “把第二页排紧些”“恢复上次改动” | 读取指定本地谱面的最新状态，按下方编辑或撤销流程处理 | 核对目标文件和保存结果，不新建副本 |

“找谱”与“写谱”不同。没有匹配结果时说明查了什么，不自行补写曲谱。若用户说“第二个”，沿用上一轮列表的目标，列表失效时重新核对歌本、曲号，不把行号当文件 ID。只在多个候选会导致改错文件时询问。幻灯片用 slides，媒体、歌词库与现场控制用 workspace，界面定位用 ui-actions。

## 连接前提

用户在咏慕投影“文件 → MCP”打开连接窗口，点击“启用”，提供 URL 与 Authorization Bearer 令牌。AI 与 MCP 是文件菜单中相邻的同级入口，MCP 位于 AI 下方。
首次及未记录选择的旧配置默认关闭。成功启用后，下次启动自动恢复；点“停用”或确认重置 KEY 后保持关闭。普通重启保留令牌，URL 不变时复用配置，不要求重装。
连接页直接列出127.0.0.1和当前所有可用私网IPv4地址；无需选择模式、网卡或填写地址。启用时并行监听这些精确地址，默认端口8765，保留已有端口；端口占用整体启动失败，不静默换端口。
一键复制标准mcpServers.yongmu及endpoint_candidates地址列表，由AI按客户端所在电脑选择URL；同机用127.0.0.1，远端用可达私网地址，只验证列出的候选，不扫描其它地址。每次启动重新枚举网卡，不持久化模式、网卡ID或手工地址；同账号KEY保持。网络变化后停用再启用并重新复制。
只有用户明确确认“重置访问令牌”才更换令牌。
客户端连接名称使用 yongmu；界面名称为 MCP，命名调整不轮换已有 KEY，URL 不变时不需重装。首次从临时令牌实现升级需重新复制一次。使用说明位于同一窗口“使用说明”，KEY 重置在“KEY 管理”内二次确认，
以及 `docs/usage/canvas-mcp.html`；按钮为“复制配置信息给 AI”，复制内容附连接配置与能力发现步骤；当前工具以运行中 tools/list 为准。
使用客户端已有的 MCP 配置或 HTTP 工具连接，不猜测地址，不扫描客户网络；令牌仅用于请求头，
不回显、不记录、不提交。同机客户端使用127地址；另一台电脑使用已启用的网卡URL，双方网络需可达、监听端口需放行，不同子网还需路由互通。127始终指向客户端自身，不是远程用户电脑。SKILLS只是操作说明，不建立客户端通路；账号与KEY校验在本机和局域网端点一致。

## 操作顺序

### 核心：帮助不会写谱码的客户从零打谱

1. 客户提供歌谱截图或创作描述。直接理解图像，识别标题、调号、拍号、音高 / 时值、休止、连线、歌词和分节。
   模糊音符或拍号询问客户或请求局部清晰图，不猜测；不要求客户自己编写谱码。
2. 将识别结果整理为程序支持的完整谱文（T、1=、Q、C1/C2 等），使用 [简谱语法参考](../../docs/research/shigeben-structured-score-script-reference.md) 与当前渲染器支持范围。
   不把图片 base64 当谱文，不声称 MCP 自带 OCR 或视觉模型。
3. get_score_folders 选择客户指定的已导入本地文件夹；有多个且用户未指定时询问保存位置。
4. preview_structured_score 提交 folderId、title、notation、layout，得到 draftId 与 PNG；这是正式引擎预览，不创建正式歌谱。
   逐页核对与来源图的音符、时值、歌词对应，draftId/page 可取其他页；必要时改谱文重新预览。
5. 用户已经明确要求“帮我创建 / 按这张图新建”且无识别歧义时，自动完成预览检查和新建，不要求客户逐项操作；未授权写入时先确认。调用 create_structured_score（folderId、draftId）。
   默认不打开；用户要打开时显式 openAfterCreate=true。现场投影或本地编辑器使用中只保存。
6. 核对 saved、registered、opened、path，登记失败重试同一 draftId，不新建第二份。草稿30分钟、最多4份、重启后需重新预览。
   同名自动编号不覆盖原件；已保存文件有新编辑时停止重试，读取最新对象。
7. 创建并登记成功后用客户语言回复：“已创建《名称》。保存位置：path。打开方式：openLocation。”
   必须依据 saved / registered 的实际结果，失败不能报已创建完成；若只保存未登记或未打开，说明现状与恢复入口。
   不把 draftId、工具名、JSON 参数等技术流程交给不会写谱码的客户。识别含糊才询问，不反复索要已授权操作确认。
   创建成功不代表识谱准确、打印或投影设备验收通过。

### 已有码谱 / 幻灯片编辑

已有码谱默认无需客户在主窗口打开。先确认`tools/list`包含`list_structured_scores`，按用户指定曲名/文件夹检索；用`offset/limit/nextOffset`取全目录，`includeData=true`每批最多20首读取谱文/歌词。仅操作已导入的`.cscore`或携带结构数据PNG，损坏/缺失项独立报错，不扫描任意磁盘。
选定返回的`path`后，调用`get_structured_score_state(path)`；编辑、预览、画布、确认保存和撤销都传同一`path/id/expectedStateSha256/expectedFileSha256`。`show_structured_score_page(path)`只返回后台预览，`get_preview_image`仍是主画面，不拿它冒充后台目标。后台排版只写该曲目，不改文件夹/全局默认；`useFolderRenderStyle=true`可恢复目录方案。目标正在显示、本地编辑器使用中、关键帧或文件冲突时停止，不绕过保护。批量请求逐首预览、核对、确认，报告成功/失败，不猜测音乐内容、不自动写入未授权曲目。
老服务缺少后台工具时，才回退到下面的当前窗口流程；不声称旧安装程序已具备新接口。

1. initialize / tools/list，确认实际可用工具；不把此文列出的功能当成服务器当前能力。
2. get_app_state；get_structured_score_state 或 get_text_editor_state 读取当前对象。
3. 码谱修改使用刚读取的 id 和 expectedNotationSha256；只执行用户明确要求的修改。
   本地编辑器打开、身份变化、哈希冲突、合页不可用或关键帧限制时停止，不绕过保护。
4. set_structured_score_notation 会渲染并保存当前文件；set_structured_score_layout 会保存版式；
   show_structured_score_page 的 page 从 1 开始。新建使用上述草稿流程。
   排版不满意时优先使用新的预览流程，避免直接写谱文试错。
5. get_preview_image 查看主程序实际预览，必要时继续最小修正；不可仅凭工具返回 ok 就声称排版已正确。
6. 幻灯片优先 get_skill(id=slides)，通过 list_slide_projects/get_slide_project/get_slide_state 定位项目和页面，
   按返回 canvas.width/height 和 stateSha256 批量编辑、后台预览。当前文本框入口 select_textbox / move_textbox /
   set_textbox_text 保留兼容；此流程需要调用 save_text_editor_state 持久化。后台 apply_slide_elements 则直接保存。
7. 再读状态确认结果，区分数据保存、主显示、投影设备和客户主观验收。用户可在程序关闭 MCP 结束控制。

### 已有码谱的排版与画布微调

1. get_structured_score_state 读取id/stateSha256及有效模板、分页状态。新增工具仍以tools/list实际可用为准。
2. preview_structured_score_edit 可选模板presetId、允许的parameters、二维正整数pageLines或automaticPagination=true；仅排版时不要改notation。智能正文字号是候选上限，不承诺固定值。预览不保存、不切换主画面。
3. 局部移动用get_structured_score_canvas读取指定页真实元素id/边界，不能把截图像素作为页面坐标。preview_structured_score_canvas_edit按elementIds组传dx/dy和可选scale；同组同页，整行移动包括音符、歌词、减时线、八度点、小节线和连线，不能只移动歌词破坏对位。
4. 可传draftId继续修改同一来源的草稿或查看别页。草稿最多4份/30分钟，重启失效；必须逐页检查，自动碰撞消除未实现。
5. 用户确认后commit_structured_score_edit传id/expectedStateSha256/draftId/confirm=true。冲突、编辑器打开、关键帧或投影锁时停止，不绕过。成功再读状态并查主显示；saved=false只是预览。
6. undo_structured_score_edit只撤销最近一次上述确认应用，要求同一谱且无后续编辑；不是无限历史或文件备份。未确认的草稿丢弃即可，不需要撤销文件。

不要执行任意 shell，不操作未暴露的功能，不因接通就升级、安装、提交、推送或发布程序。
删除、覆盖大批内容或改变现场投影等有影响动作必须有明确的用户请求。

## HTTP 备用方式

若当前执行环境没有动态 MCP 工具，且用户明确允许用本机 HTTP 客户端，可请求：

```http
POST /mcp/tools/call
Authorization: Bearer TOKEN
Content-Type: application/json

{"tool":"get_structured_score_state","arguments":{}}
```

get_preview_image 的备用 HTTP 响应 data 含 width、height、base64Png；解码到本机临时 PNG 后查看。
不要将图像 base64 或令牌整段贴回聊天。标准 MCP tools/call 返回可显示的 image 内容块。

## 统一程序接口

yongmu 不是单纯的打谱 MCP。工具由 application / text-editor / slides / scores / assistant 及媒体、圣经、投影、NDI、AI面板、字幕模块统一注册，
以后扩展仍使用同一个连接；先读取 tools/list，不虚构还未实现的工具。
“功能模块”中单独勾选要开放的工具，更改后刷新工具列表。常规、幻灯片、在线搜歌谱等默认开放；投影、NDI 等需单独勾选。仅在目录存在时使用 get_capabilities、list_skills 和 get_skill；slides 技能管理幻灯片，online-scores 技能通过 search_online_scores 按歌名或歌词查找码谱和歌谱图片。
workspace技能覆盖程序各模块，get_module_actions按实际模块列出操作、参数和逐操作权限；不模拟点击、不猜测未接入功能。
幻灯片完整功能通过get_slide_capabilities按组查询，目录同时核对工具注册、参数字段与界面声明；
pending-interface/product-placeholder只用于查漏，不是工具。directInterface、模块启用与业务验收分别判断。
功能模块页左侧功能名选择示例，独立胶囊开关一次点击启停并自动保存；右侧只显示“可以这样对AI说”的自然语言示例，可直接复制。客户页不显示模块/操作数量、工具说明、顶部说明块或底部保存成功提示；必要错误与未授权原因保留，未授权开关置灰。
通用界面写操作要求自身与目标模块均勾选，并通过当前会话及逐工具许可检查，无需全选。全界面功能声明用get_function_catalog，运行时标准按钮/菜单/参数用get_ui_actions；读取ui-actions技能后
调用invoke_ui_action/set_ui_value和get_ui_operation，保留原Command/事件/绑定以及账号权限，异步入口调用不等于业务完成。
MCP KEY 仅授予连接，受保护模块与界面使用相同账号功能权限，每次调用重新检查；登录/到期/功能未开通等状态以返回结果为准，
用户在程序内完成登录或刷新授权后再重试，不通过旧文本框工具、其他模块或修改许可绕过。
技能是内置 Markdown 操作说明，实际工具仍以 tools/list 为准，不自动执行脚本或安装第三方技能。
客户只需发图片或想法，AI 负责实际可用功能内的执行、验证和结果说明，不承诺无条件“搞定一切”。

MCP仅在已登录且签名许可绑定有效时可发现及调用；模块与功能许可逐请求复核。退出或账号变化取消旧请求，切换账号轮换KEY；登录/激活/凭据界面保持用户交互。幻灯片全部已实现业务接口和草稿、跨页、视频、经文、撤回流程见slides技能，实际可用工具仍以当前服务tools/list为准。

幻灯片整份制作用create_slide_deck一次创建全部页面并保存/缩略图；旧式后台逐页编辑完finalize_slide_project，现场文本工具先save_text_editor_state。重试复用原项目，不反复建项目1；productionComplete和全部缩略图成功后才报告制作完成。
