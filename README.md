# 咏慕投影 / CanvasCast

主程序源码目录：`D:/img/Canvas`。开发规则见 `D:/img/Canvas/AGENTS.md`。

## 目录
| 目录/文件 | 用途 |
|---|---|
| `UI`、`ViewModels` | 界面、交互与视图状态 |
| `Managers` | 模块协调、投影和导入导出 |
| `Services`、`Core`、`Utils` | 业务服务、配置、资源与渲染基础设施 |
| `Database`、`Repositories`、`Models` | 数据模型、持久化及查询 |
| `data`、`Fonts`、根目录图标/图片 | 正式程序资源 |
| `BuildTools` | 正式资源打包源码，不是测试项目 |
| `.github` | GitHub Actions 构建/发布 |
| `skills`、`docs` | 精简项目入口、发布技能与维护中的说明 |
| `App.xaml*`、`ImageColorChanger.csproj`、`ImageColorChanger.sln` | 程序和构建入口 |
| `updata`、`CHANGELOG.md` | 更新元数据、客户日志 |

只修改和验证这份主源码，不先复制工程做一遍副本实现。
需要编译时运行 `dotnet build D:/img/Canvas/ImageColorChanger.csproj`。
标准 `bin/obj` 为可重建产物，不纳入 Git；不能将正在使用的构建输出与历史资料混为一类。

官网源仓库为 `D:/img/cloudflare/cf-admin`，这里不保留镜像。
旧测试、副本、原型、编译产物和历史执行记录已移到 `D:/img/Canvas-archive/20261122-cleanup/removed`。
此次清理可恢复，不表示旧测试或历史记录继续参与开发。

## 文档导航

维护中的文档统一从 [文档总索引](docs/README.md) 进入，包含使用、架构、模块维护、开发规范、发布、独立研究和设计。历史失效资料已可恢复归档，不再混在当前入口中。
