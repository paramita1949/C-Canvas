# 执行接口与证据

本文件按需查阅，提供命令与操作细节；不是每次发布的逐项审计清单。快速路径只记录本次必要的版本、commit SHA、CI 文件、保护包、成品 GitHub、网盘和网站结果。已有且与当前内容身份一致的结果直接复用；不重复测试、审查、下载或校验。出了具体问题再展开相应小节。

## 项目和身份

- TARGET：`D:/img/Canvas`；技术项目 `ImageColorChanger.csproj`、输出 `CanvasCast.dll`。
- 用 Git remote 实时确认仓库，目前 `paramita1949/C-Canvas`。不硬编码历史版本、build号、SHA 或日期。
- 新版本按当前四段版本递增：末段加一至 9；到 9 后归零并向前一段进一，必要时连续进位（如 `6.1.3.9 → 6.1.4.0`、`6.9.9.9 → 7.0.0.0`），用户明确版本优先。元数据同步 `Version/FileVersion/AssemblyVersion`、`CHANGELOG.md`、`updata/latest.txt`（纯版本）和 `updata/read.txt`（唯一总日志：顶部新增本版条目，仅保留最近10次版本更新，超出时删除最旧条目）。日期来自本次 changelog。
- `updata/versions.txt` 是网盘实际可下载包索引，不是 Git push 时臆造的发布历史。发布时把主仓库全部已完成、可发布的源码、必要资源和维护文档汇总为一次提交，不只提交当前聊天改动，不按功能拆分。未提交不等于未完成；真正未完成的内容须明确说明，再决定延后或排除。明确 allowlist 用于排除凭据、临时产物和用户数据，不用于遗漏其他聊天已完成的业务改动；不盲目 `git add .`。
- `updata/read.txt` 是唯一总更新日志；发布上传时更新网盘根路径 `/read.txt`。禁止新增/维护 `release-notes-versions.txt`，禁止把日志拆成逐版本文件清单供更新窗口遍历、筛选或拼接。`versions.txt` 仍只负责包库存与回退版本列表。
- 版本回退说明仍按目标版本的版本目录读取（如 `/v{version}/read.txt`）；它不是更新窗口总日志来源。上传总日志时不得把整份总日志误当作该版本的独立回退说明；仅在发布包配置提供独立单版本说明时上传该文件。
- 版本发布不做发布前本地主工程/Release build；推送后只用该 SHA 的 GitHub Actions CI 构建并产出发布包。CI 失败需要定位时，才按报错做最小本地诊断；CI 成功后不再重复本地构建。版本/文案-only 只做必要的元数据一致性核对。

## 客户日志写作规则

适用：后续 `CHANGELOG.md` 的版本说明、`updata/read.txt`、官网三页更新说明及 GitHub Release 的用户更新说明。工程记录留在提交、验证报告及事务证据中，不复制到客户日志。默认不改已发布的历史日志，除非用户另行要求。

1. **按客户价值筛选**：只写用户能感知的功能新增、使用方式调整、体验改善和问题修复。全量同步代码≠逐项公开工程细节；同一功能的多个修改合并为一条。
2. **简洁有重点**：通常3—5条，默认不超过6条；小更新1—2条即可，不凑条数。每条一句话，优先20—45字，确需说明时可稍长，不展开实现过程。重要变化在前，细小调整省略。
3. **分类清楚**：用【新增】、【优化】、【修复】开头；只有实际存在的类别才出现。描述结构为“功能名称＋用户得到的变化”，不强行填满三类。
4. **工程细节不进入客户日志**：不写文件名、函数、字段、WPF、解析解、阻尼参数、帧时间、缓存生命周期、异步回调、哈希、测试数、CI、加密和部署步骤。用户必须操作的文件名或兼容性条件除外。GitHub自动构建元数据可独立保留，不混进用户更新条目。
5. **准确而不夸大**：禁止无依据的“彻底解决”“全面提升”“零卡顿”及性能百分比；不能把内部重构包装成新增功能。没有明确用户影响的调整不写“优化若干细节”等空话。
6. **保留必要提醒**：默认设置变化、功能移除、操作入口变化、兼容性要求或需要客户操作时必须单独提醒，简要说明“影响谁、发生什么、要不要操作”；普通用户不必关心的数值省略。新用户默认变化要与已有用户设置是否保留区分，不承诺未经确认的设置保留。
7. **各渠道一致**：先形成同一份客户文案，再同步客户端、官网和 GitHub 用户说明；允许编号、Markdown及HTML形式不同，不允许功能含义不同。首页横幅只写最重要的一句，不塞完整日志。版本和日期独立显示。

以6.1.3.4为例，后续写法可参考（仅示例，不重新发布历史版本）：

- 【新增】经文柔滑滚动，提供三档速度，默认使用1档。
- 【优化】简化经文滚动菜单，选择档位即可切换滚动方式。
- 【优化】改善大图加载与幻灯片切换体验。
- 【优化】调整新建配置的圣经默认设置，已有设置保持不变。

示例若用于正式日志，需先确认对应事实；需要客户操作的提醒另起一行，不另造工程分类。

发布前只需做一次文案筛选：客户能看懂吗？能知道哪个功能变了以及有何影响吗？是否混入工程细节、重复或无依据承诺？无用户影响的条目删去，不因此删除源码改动或跳过发布门禁。

## GitHub 到保护包（按需）

用 `gh auth status`、`gh run list/view --json headSha,status,conclusion` 找**本次提交**，等待该 run success。通过 `gh api repos/{owner}/{repo}/releases/tags/{tag}` 核对 assets；`gh release download {tag} --pattern Canvas-Update.zip --dir {run}/CI-original` 下载，核验 GitHub digest、size。若 digest 未提供，记录缺项，不能宣称已匹配官方 digest。

从包 DLL 读取 File/AssemblyVersion 与 ProductVersion（含 Git SHA），不信桌面文件名。原始包归档后解到隔离 CI-input，保护输出独立目录。

后续原始 `Canvas-Update.zip` 不得包含 `data/splash` 目录或其中的文件；CI 在压包后检查这一点，不再要求开屏图片数量或图片哈希匹配。保护重压只替换 DLL，不补入开屏图片。源目录、完整 `YongMu.zip` 的正式资源和用户已有图片保持不变；不自动修改已发布的旧更新包。

```powershell
& 'C:/Program Files (x86)/Eziriz/.NET Reactor/dotNET_Reactor.Console.exe' `
  -project 'C:/Users/Administrator/Desktop/123.nrproj' `
  -file "$run/CI-input/CanvasCast.dll" `
  -targetfile "$run/protected/CanvasCast.dll" -nodialog -licensed
```

前后记录 `123.nrproj` SHA256，**不改保护配置**。保护 DLL 不等于 DLL 换名；要求输出非空、hash改变、版本与 commit保留。原 ZIP 重新打包仅替换准确 entry `CanvasCast.dll`；entry集合/顺序与所有其他entry字节不变，CRC通过。分别记录 original ZIP、protected DLL、protected ZIP 三种哈希。

保护后 runtime smoke：真实入口 `ImageColorChanger.App.Main` 能加载资源/UpdateWindow。仅复用本次能定位且已核验的验证入口，不再引用已不存在的主目录release-txn模板，也不默认新建测试工程。若使用受控WPF入口验证，仅拦截首个Priority.Send业务启动回调；不得构造 App 后无限制 pump 触发 DB/主窗口；外部 library-host 不足以证明真实入口资源失效。明确这不证明安装客户端完整启动/升级。

## 绿色版、安装版与桌面更新 EXE（按需）

**当前执行策略：先迭代几个版本，继续上传绿色 ZIP、Canvas-Update.zip 和安装 EXE。更新 EXE 的构建及上传暂缓，以下自助更新 EXE 说明保留为未来入口，不作为当前发布门禁；何时切换由用户明确决定。**

本次云端 `build-release.yml` 的正式包身份：`YongMu.zip` 是完整程序包，作为绿色版基础包；`Canvas-Update.zip` 是增量更新包。workflow 上传 artifacts 名为 `Build-Full-{run_number}` 与 `Build-Update-{run_number}`，同时会发布在该源码仓 Release。两者必须来自同一个成功 run 和同一个 `headSha`。先下载两种原始包，再读取其目录清单与 DLL 版本/SHA，不按文件名猜测 DLL 的 ZIP entry 路径。

以同一 CI DLL 和原 `123.nrproj` 产生一次受保护 DLL，核对其文件版本、产品版本、提交 SHA、非空和哈希变化。将该 DLL 替换绿色版 ZIP 中实际核实的 `CanvasCast.dll` entry；保留其他 entry 原始字节、顺序和名称，并核 CRC。更新 ZIP 在替换 DLL 后必须重生成 `canvas-update.json` 文件摘要，再作为桌面自助更新器内嵌载荷；当前直接作为程序内更新包上传；未来启用更新 EXE 后的附件兼容策略另按过渡版本覆盖情况决定。原始 CI 包不覆盖。

安装版从受保护完整程序目录生成，不对已编译的安装器 EXE 再运行 Reactor。先取得旧版与本版的程序文件清单，使用 `BuildTools/Installer/WriteCleanup.ps1` 生成本版 `CleanupFile`，再以 `BuildTools/Installer/CanvasSetup.iss` 编译安装器；传入本次工程版本、受保护 `SourceDir`、本轮仓库外 `OutputDir` 和生成的 `CleanupFile`。解析本机 Inno Setup 编译器实际路径后调用 `ISCC.exe`，不猜测安装位置。检查安装器存在、非空、版本身份匹配和 SHA-256；这不等于完成真实安装/升级验收。旧程序清单必须来自用户批准的基准包或成品仓库中身份匹配的上一版；无法取得时停止安装版制作，不用源码仓已清理的旧 Release 猜测。

### 双击运行的桌面更新 EXE（保留实现，暂不生成）

客户手动下载的更新成品应是独立 `Canvas-Update.exe`。它把受保护的 `Canvas-Update.zip` 作为内嵌载荷，双击后显示版本与目标安装位置，先核内嵌 ZIP 的 SHA-256 和更新清单，再定位现有安装目录、请求关闭正在运行的软件、解压到本地暂存目录，调用仓库已有的事务更新执行器完成文件清单校验、用户数据排除、备份和失败回滚，成功后启动新版本。不得用批处理直接覆盖安装目录，也不得跳过已有 updater 的路径、hash、锁和回滚约束。

独立更新工具已实现于 BuildTools/UpdateLauncher（正式发布工具，不是测试工程），使用 .NET 8/WPF、自包含 win-x64 单文件发布；客户无需另装 .NET。项目编译链接 Services/UpdateTransaction.cs、嵌入现有 UpdateTransactionRunner.ps1 与更新 ZIP/身份清单。Build.ps1 校验传入 ZIP 摘要、清单版本和包类型，构建后实际运行 EXE 的 --verify-payload 复核内嵌载荷。输出必须位于仓库外，已有同名 EXE 时拒绝覆盖；FrameworkDependent 仅供开发验证，不作为客户包。

实际调用链：Program.Main → UpdateWindow / 命令行 → UpdateEngine.ValidateAsync/ApplyAsync → PreparePayload → 共享 UpdateTransaction.CreatePlan → 现有事务 runner → 主程序 UpdateRecovery 的健康握手。默认 Restart=true、ParentPid=0（独立窗口等待而不是等待自身退出）、授权110秒；文件日志避免新进程继承 stdout 管道导致收尾卡住。更新前校验主 DLL 元数据中的 CanvasCast 标识与版本，拒绝降级、假目录、联接、路径越界、重复/未声明/受保护文件和损坏包；自动发现运行中/注册表/默认安装目录，多目录由用户选择，绿色目录可手动选择。只请求正常关闭，不强杀、不丢未保存内容；未退出则不改文件。中断或失败保留事务和 recover.cmd，成功清理临时载荷但保留备份。无现有安装时要求下载安装版，不把增量包当全新安装。

构建命令（受保护 ZIP 的清单必须先重生成）：

~~~powershell
& D:/img/Canvas/BuildTools/UpdateLauncher/Build.ps1 -PackagePath $protectedZip -PackageSha256 $protectedZipSha256 -OutputDirectory $updateExeOutput
~~~

同一受保护 ZIP 的 SHA 与内嵌版本是唯一包身份；内嵌 SHA 能拒绝损坏，不替代发布者 Authenticode 签名。真实客户旧版、DPI、多实例、权限提升、安装升级的设备验收不能由受控替身测试推定。程序内原 ZIP 更新协议不变，无需旧客户端先升级才能使用这个独立 EXE。

当前正式三种成品为受保护绿色版 `YongMu.zip`、`Canvas-Update.zip`、安装器 EXE。分别记录身份和摘要，并用多附件上传工具在同一草稿 Release 上传、核验，最后发布。仅用户明确启用更新 EXE 后，才执行上述自助更新器构建；需先证明主程序下载与启动 EXE 的对接、过渡旧版本升级及失败恢复已完成。

## GitHub 成品仓库与上传（按需）

- 公开成品仓库：`https://github.com/Booyong/yongmu`；源码仍由实际 Git remote 确认，不切换源码 remote 或 `gh auth switch`。
- 本机凭据：`C:/Users/Administrator/.config/CanvasRelease/github-yongmu.token.dpapi`。只记录这个引用，不记录 Token。工具使用 Windows DPAPI 当前用户解密，并仅给 `gh` 子进程设置 `GH_TOKEN`；读取 `/user` 确认身份，读取公开仓库本身不能证明写权限或完整授权范围。
- 当前发布附件是受保护绿色版 ZIP、`Canvas-Update.zip`、安装版 EXE 和自动生成的 `SHA256SUMS.txt`。每个附件须小于 2 GiB；不把成品提交进 Git。先复用当前事务的版本、CI SHA、各成品 SHA-256；上传工具的哈希/ZIP CRC 校验不替代 DLL 保护证明或更新 EXE 的真实升级验收。
- 工具先创建草稿，上传后核对远端附件 size/digest；远端没有 digest 时才下载比对。相同 tag/附件已有匹配证据时复用，附件不符则停止，禁止 `--clobber` 覆盖。只有显式 `--publish` 才转正式 Release；此时才更新 latest，测试始终保持草稿。

单独测试上传（`$run` 为当前仓库外事务目录，首次省略 tag 会生成唯一 tag，失败续行使用报告中的同一 tag）：

```powershell
python -X utf8 'D:/img/Canvas/skills/canvas-release/scripts/github_release.py' test-upload `
  --output-dir "$run/github-upload-test"
```

正式上传命令（仅在用户授权的发布事务中使用）：

```powershell
python -X utf8 'D:/img/Canvas/skills/canvas-release/scripts/github_release.py' upload `
  --version $version --ci-sha $commit --package $greenZip --sha256 $greenZipSha256 `
  --extra-asset $protectedZip $protectedZipSha256 --extra-asset $installerExe $installerExeSha256 `
  --notes $singleVersionCustomerNotes --output-dir "$run/github-product" --publish
```

工具输出/报告不含密钥，记录账号、仓库、tag、draft 状态、附件 size/hash、命令 stdout/stderr 与退出码。测试草稿保留以供复查，不自动删除；它不代表正式包上传、大文件速度或客户端更新通过。`read.txt` 的唯一权威路径和最近10次规则不变；成品 Release 的客户说明不能成为客户端遍历拼接日志的新入口。GitHub 最新3个正式成品的保留在本轮未授权删除时不自动执行，R2 原最新3包策略不变。

### 客户端下载配置（源码已改造，是否发布/部署须另核对）

- 管理源仍是 `D:/img/cloudflare/cf-admin`，后台“运营配置”中的 `github_update_enabled`、`github_proxy_prefixes` 写入 `runtime_settings`（Supabase 与 D1）。仓库固定 `Booyong/yongmu`，加速前缀是 HTTPS 根地址，不填 Token、不填完整 ZIP 链接，最多6个；默认列表为 `https://v6.gh-proxy.org/`、`https://githubproxy.cc/`、`https://v4.gh-proxy.org/`、`https://gh-proxy.com/`、`https://ghfast.top/`、`https://gh-proxy.org/`。这6个地址在2026-12-08的14候选复测中均完成校验文件和1 MiB样本校验，不代表全国速度或长期可用；`.com/.org/v4/v6` 是关联服务节点，非4个独立供应商。
- 后台已保存的自定义列表（包括主动清空）保持不变，不用源码默认值覆盖运营配置。需要全部6条时点击“填入本次验证通过的6条线路”并保存；首次部署前这仅是源码变更，不能声称线上列表已更新。超时、证书失败、内容不符或直接跳转官方的候选不默认加入。
- 当前客户端实际调用 `AuthEndpointCatalog` 的 Supabase `canvas-client-version-report`，不是只调用官网旧路由。该 Edge Function 与官网兼容 `POST /api/client/version/report` 均支持 `{ "action": "update-package", "version": "VERSION" }`，返回 `update_package` 或 null。请求不携带上传 Token，不新增使用记录；后台直连官方 API 获取该版本公开正式 Release 的 digest，并缓存资产元数据。
- `update_package` 包含 version/file_name/size/sha256/官方身份 URL 与加速 download_urls。客户端验证固定仓库、版本和 SHA-256 格式；官方身份 URL 不进入下载候选。镜像 302 到 GitHub 官方资产域名会被拒绝，加速失败时尝试同版本网盘备用且保持大小/哈希校验。不完整、空包、206部分响应、哈希不符均不得解压应用。
- 元数据仍沿用网盘 `/latest.txt`、唯一总 `/read.txt`，`update_base_urls` 不可填 GitHub 加速前缀。没有公开正式 Release/digest、后台未部署、禁用 GitHub或清空前缀时回落原网盘，旧客户端仍可走旧通道。
- 首次需发布新版客户端并部署官网与 Supabase 对应函数；后续仅增删代理前缀/切换开关不必再次更新程序。客户端清单缓存约5分钟，应重新检查更新；已打开的旧更新窗口需重新打开，不承诺正在下载的任务立即换线。测试样本来自单机现有网络，不能据此宣称全国大文件速度。

## R2 上传与保留（按需）

上传配置 `D:/img/cloudflare/Cloudflare-R2/scripts/version-upload.config.json`（只读使用，不输出密码/token）。桌面包如已存在且身份不同，先归档，不覆盖不明文件。把当前保护包放至配置要求的包路径；核对 config 指向此版本包/metadata。

```powershell
& $pwsh -NoProfile -File 'D:/img/cloudflare/Cloudflare-R2/scripts/upload-version-package.ps1' `
  -Version $version -ConfigPath 'D:/img/cloudflare/Cloudflare-R2/scripts/version-upload.config.json' -DryRun
# dry-run exit0且目标正确后，相同命令去掉-DryRun
```

`$pwsh` 使用可用 PowerShell 7（本机可用路径 `C:/Users/Administrator/.cache/codex-runtimes/codex-primary-runtime/dependencies/native/powershell/pwsh.exe`）。设置 `$ProgressPreference='SilentlyContinue'`。

上传器自动调用 sibling `prune-update-packages.ps1`。正常发布确认上传器指向本次版本并成功后即可继续，不另做重复 dry-run 与重复下载。仅在上传结果不明、配置目标变化或需诊断时，下载比对 SHA256 并刷新 inventory。保留策略由上传器执行；不得手工删除无关根目录文件或官网历史。

成功上传后确认本次版本的 latest/index/日志和包可访问；仅当上传器未提供成功结果或发现内容不符时，执行详细 GET、哈希及 inventory 诊断。若不足3包，保留全部。永久客户端地址 `https://pan.019890311.xyz/raw/latest.txt` 仅在本次发布改变该地址相关内容时核对。

## 官网（按需）

唯一源 `D:/img/cloudflare/cf-admin`，不用 Canvas 镜像。修改 `public/index.html`、`public/bible-projection.html`、`public/changelog.html`：本次全部日志、日期、首页 softwareVersion/datePublished/footer、single current card/history排序。

只更新需要改变的页面和本次客户日志。通常不重跑无关站点测试；对变更文件做必要的语法/差异检查后部署：
```text
npx --no-install wrangler pages deploy public --project-name auth-cf --branch master --commit-dirty=true
```
未请求官网 Git push则不额外提交官网仓库。部署完成后确认相关线上页面可访问且显示本次版本与日志。只有页面异常或内容不一致时才扩展到三页逐项核对、截图和源码哈希比对。

## 可选桌面清理

桌面临时包清理不是快速发布的必需步骤。仅用户明确要求清理时才执行；先确保保护包已归档且用户要求的交付完成，再按下列流程清理。不得为了发布完成自动删除桌面文件。

如需清理，先保留保护 ZIP 到当前 run，生成 `release-complete.json`。清理 helper检查证据文件digest与命令exit0，但**不替代 executor 核验命令结果和每项语义**。不要把一次无关exit0作为全部gates证据。

manifest 必须包含：
- `version` 四段版本，`commit` 40位SHA；
- `package_path` 当前run归档保护ZIP绝对路径，`package_sha256`；
- `project_path` 原桌面 `123.nrproj` 绝对路径，`project_sha256`；
- `gates` 以下全部key：`source_verification, github_push, ci_asset, reactor_protection, protected_runtime, dll_only_zip, r2_upload, r2_verify, retention3, site_tests, site_deploy, site_live`；
- 每gate `{ "status": "pass", "evidence_path": "ABSOLUTE_GATE_JSON", "evidence_sha256": "SHA256" }`。gate JSON须有本次实际 `command` 数组、`stdout`、`stderr`、`exit_status:0`；内容核验可用单独验证命令。

```text
python -X utf8 D:/img/Canvas/skills/canvas-release/scripts/cleanup_desktop.py --manifest ABSOLUTE_RELEASE_COMPLETE_JSON --receipt ABSOLUTE_DESKTOP_CLEANUP_JSON
```

默认Desktop为当前用户Desktop。`--desktop` 仅供fixture测试或用户明确指定的桌面目录。只unlink确切 `Canvas-Update.zip`，不递归扫描/删除。receipt写明版本/commit/包hash/manifest hash与deleted状态。missing包且无有效receipt是未证明，不冒充成功；同identity有效receipt则 `already_cleaned`。

最终 checkpoint `status=complete`、`NEXT_EXECUTABLE_ACTION=null`，仅当所有gate及cleanup有观察到的结果。失败时checkpoint绑定首个未完成命令。
