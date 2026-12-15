---
name: yongmu
description: 帮助不会编写谱码的客户通过截图或描述从零创作码谱，调用 Canvas MCP 预览、确认新建，并继续编辑。
---

# yongmu MCP 控制

## 连接前提

用户在咏慕投影“文件 → MCP”打开连接窗口，点击“启用”，提供 URL 与 Authorization Bearer 令牌。AI 与 MCP 是文件菜单中相邻的同级入口，MCP 位于 AI 下方。
普通重启保留令牌，程序重启后仍需手动启用；URL 不变时复用配置，不要求重装。
只有用户明确确认“重置访问令牌”才更换令牌；换网或端口占用可能改变 URL，更新地址即可。
客户端连接名称使用 yongmu；界面名称为 MCP，命名调整不轮换已有 KEY，URL 不变时不需重装。首次从临时令牌实现升级需重新复制一次。使用说明位于同一窗口“使用说明”，KEY 重置在“KEY 管理”内二次确认，
以及 `docs/usage/canvas-mcp.html`；当前工具以运行中 tools/list 为准。
使用客户端已有的 MCP 配置或 HTTP 工具连接，不猜测地址，不扫描客户网络；令牌仅用于请求头，
不回显、不记录、不提交。局域网不可达时先说明需要 VPN / 隧道，SKILLS 本身不能连通网络。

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
7. 最终只用客户语言回复：“已创建《名称》。保存位置：path。打开方式：openLocation。”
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
6. 幻灯片按当前文本框 id 调用 select_textbox / move_textbox / set_textbox_text；需要持久化时调用 save_text_editor_state。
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

yongmu 不是单纯的打谱 MCP。工具由 application / text-editor / scores 模块统一注册，
以后扩展仍使用同一个连接；先读取 tools/list，不虚构还未实现的工具。
客户只需发图片或想法，AI 负责实际可用功能内的执行、验证和结果说明，不承诺无条件“搞定一切”。
