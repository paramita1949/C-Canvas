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
| 配置/默认值 | `Core/ConfigManager*.cs` |
| 数据库/持久化 | `Database`、`Repositories` |
| 授权 | `Services/Licensing`、`Services/Auth` |
| 图像/文本渲染 | `Core/SkiaTextRenderer*.cs`、实际调用的布局与渲染模块 |

先定位并读取实际文件；MainWindow/ProjectionManager 使用 partial，不把示例入口当成固定文件清单。
CodeGraph 可用时先缩小范围，失败时直接检查相关源码。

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
