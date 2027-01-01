---
name: project-context
description: "CanvasCast（咏慕投影）主仓库架构、源码入口与必要构建工具。开始本仓库任务时读取，开发规则以根目录 AGENTS.md 为准。"
---

# Canvas 项目入口

## 当前对象
- 主源码：`D:/img/Canvas`；主工程：`ImageColorChanger.csproj`；主解决方案：`ImageColorChanger.sln`。
- .NET 8 WPF 桌面投影程序，包含圣经、歌词、图像、视频、字幕及 NDI。
- 开发规则唯一入口：`D:/img/Canvas/AGENTS.md`。直接修改主源码并按影响面验证，不先建立副本测试环境。
- 不强制创建/更新 `task_plan.md`、`progress.md`、`findings.md` 或工程门禁报告；历史归档不是当前任务。
- 当前版本和状态分别读取主工程版本字段及 Git，不使用这份文档固定旧版本或旧下一步。

## 架构与定位
`UI → Managers → Services → Database/Repositories`；`Core` 提供配置、资源和渲染基础设施。

| 需求 | 入口 |
|---|---|
| 圣经/经文/历史 | `UI/MainWindow.Bible.*.cs` |
| 幻灯片/文本框/编辑器 | `UI/MainWindow.TextEditor.*.cs` |
| 投影/NDI | `UI/MainWindow.Projection*.cs`、`Managers/ProjectionManager*.cs` |
| AI/讲章/字幕 | `UI/MainWindow.AiSermon.cs`、`UI/MainWindow.LiveCaption*.cs`、`Services/Ai` |
| MCP连接/旧设置迁移 | Services/Automation/YongMuMcpHost.cs、CanvasMcpLocalServer.cs、CanvasMcpConnectionStore.cs；本机与私网均免KEY，复制只有URL；新mcp-settings.json保留偏好，旧DPAPI只读迁移，失败默认停用且保留原件；详见docs/maintenance/canvas-mcp.md |
| MCP码谱预览参数 | `Services/Automation/CanvasMcpScoreEditingService.cs`、`YongMuScoreTools.cs`；pageLines外节内页二维整数由ReadPageLines逐项验证，保持原几何校验；详见`docs/maintenance/structured-scores.md`的MCP排版草稿章节 |
| 配置/默认值 | `Core/ConfigManager*.cs` |
| 数据库/持久化 | `Database`、`Repositories` |
| 授权 | `Services/Licensing`、`Services/Auth` |
| 图像/文本渲染 | `Core/SkiaTextRenderer*.cs`、实际调用的布局与渲染模块 |
| 图片缩放/原图模式 | `UI/MainWindow.Zoom.cs`、`UI/MainWindow.OriginalImageView.cs`、`Services/Images/OriginalImageViewController.cs`；底部滑条共用`OriginalImageLayoutPolicy`双向映射，浮标显示实际倍率100%默认，渲染帧轻量预览/停止后提交，右侧为唯一返回UI入口（顶部返回已删除），浮条按图片区悬停/捕获显示，图标有悬停文字，菜单只选模式，旧置顶字段保留兼容；详细规则见`docs/maintenance/structured-scores.md` |

先定位并读取实际文件；MainWindow/ProjectionManager 使用 partial，不把示例入口当成固定文件清单。
查文案、XAML、配置与已知标识符先用 rg。C# 语义用项目 MCP `canvas_search.roslyn`（definition、references、implementation、typeDefinition、hover、documentSymbol；输入行和 UTF-16 列从 1 开始，返回 LSP 坐标从 0 开始）。首次按需加载 ImageColorChanger.sln，后续复用；跨文件修改后若结果过期，重启服务并核对源码。调用关系用 `canvas_search.graph`，query 限 5 秒，callers/callees/impact 限 15 秒，失败直接查看源码，不阻塞开发。

本机入口 `.codex/config.toml`；依赖 Python 3.12、mcp、%LOCALAPPDATA%/CanvasSearch 下的 csharp-ls 0.30.0 与 %LOCALAPPDATA%/codegraph/current。新会话自动加载，已有会话可在仓库根运行：

```powershell
python -B .codex/canvas_search.py roslyn references Services/Images/OriginalImageLayoutPolicy.cs 7 30
python -B .codex/canvas_search.py graph query OriginalImageLayoutPolicy
```

## 必要构建

智能版码谱断行、分页、渲染异常或主动规则迭代，加载 [structured-score-renderer](../structured-score-renderer/SKILL.md)；它复用主原生渲染器进行反例与语料审计，不是另一套开发工程。
```powershell
dotnet build D:/img/Canvas/ImageColorChanger.csproj
```
仅在需要编译验证时执行。`BuildTools/PackResources.csproj` 由主工程构建目标调用，生成正式 `Resources.pak`，必须保留。
`data/assets`、`Fonts`、正式图标/图片及 NDI 安装资源不能当作可清理产物。
构建输出可以重建，不是另一个源码项目；本仓库不保留测试工程。

## 外部仓库与发布
- 官网源：`D:/img/cloudflare/cf-admin`，不维护 Canvas 内镜像。
- 网盘工具：`D:/img/cloudflare/Cloudflare-R2`。
- 发布请求加载 `D:/img/Canvas/skills/canvas-release/SKILL.md`；其他任务不自动发布。
- 网盘版本库存以远端实际存在的包为准；必要细节见 `D:/img/Canvas/docs/release/r2-release-automation.md`。
- 本次旧测试/副本/构建产物/规则归档在 `D:/img/Canvas-archive/20261122-cleanup`，不作为日常开发入口。

## 文档导航
- [文档总索引](../../docs/README.md)：使用、架构、模块维护、开发规范、发布、独立研究、设计；每类有README小索引。
- 以当前模块维护页定位源码；历史实测与待实施设计不作为现状证明，旧资料恢复位置由总索引指向仓库外归档。

## 产物清理与持续知识维护

- 用户已手动清理 Canvas-archive 曾占用上百 GB 的历史产物；不恢复这些目录、不由旧指针重建产物。长期知识主要靠技术文档，而非编译包、测试输出或整套工程副本。
- 及时清理本轮可重建、已完成且不再使用的编译/测试临时产物；不无故增加历史编译目录、测试工程、测试脚本、源码副本、逐轮日志和报告。必要验证在主工程进行，输出复用标准 bin/obj 或明确的仓库外位置。结束时检查遗漏输出，不把搬进 Canvas-archive 当成清理。
- 清理前检查 Git、用途、运行/构建占用和恢复依赖，逐项确认绝对路径位于目标目录；使用 PowerShell 原生命令与 LiteralPath，不跟随链接、不跨 shell 拼接删除命令。不按年龄、名称或体积盲删。
- 本轮自行产生的临时输出完成后删除；历史输出确认可重建、无恢复依赖后清理。保留 .git、用户数据/配置、正式资源、BuildTools/PackResources.csproj、签名/保护项目、未完成事务的必要包和最小恢复证据；失败时先保留排障所需原件，任务结束再判定可删项。发布流程的明确保留要求优先，不扩大成所有历史编译产物永久保留。
- 固定维护 D:/img/Canvas-archive/README.md、思维导图.md、函数调用说明.md。每次功能修改原位更新受影响章节，替换过时现状，不按日期/聊天复制一套文档；模块细节仍由 docs/maintenance 对应文档维护，外部文档用链接导航，避免重复全文。
- 新增或调整函数，同轮补充实际文件/类/函数、调用者 → 当前函数 → 被调用者、条件/异步/接口/事件关系、状态字段单一来源与默认值、正常/异常分支、缓存/线程/释放、实际验证与未验证、下次修改入口。只画源码确认的边，未知关系标待核对，不猜测。
- 交付前核对固定文档链接、函数名和源码，检查主目录与本轮仓库外输出是否遗留；简短清理摘要合并外部 README，记录路径、原因、数量、字节和保留理由，不增建每轮清理报告。维护页删重复/过时文字，原始历史证据不改写。
- 技能与 Markdown 修改仅核对格式、内容、链接与差异，不跑无关构建；源码导航不等于设备、投影或升级验收，不自动升版、安装、提交、推送或发布。
