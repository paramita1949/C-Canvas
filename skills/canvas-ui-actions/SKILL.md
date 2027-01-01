---
name: ui-actions
description: 在咏慕投影中找按钮、查设置、选择菜单或调整控件。优先专用业务工具，区分查看、修改和异步完成。
---

# 全程序语义操作

## 识别操作意图

- “设置在哪儿”“这个按钮为什么是灰色的”：只查位置、可见性、启用状态与已知原因。说明窗口和菜单路径，不点击、不猜原因。
- “字号现在是多少”“看看有没有勾选”：读取当前可见控件的真实值，区分未读取、未勾选和不可用。
- “把字号改到 36”“把它关掉”：先确定是幻灯片、字幕还是经文。优先相应模块；值已符合时直接报告，避免重复切换。有多个同名控件时仅询问目标窗口。
- “刚才完成了吗”：沿用 operationId 查询原任务，再核对目标状态。排队中不重复点击，超时说明尚未确认。只回报用户关心的结果，不粘贴整份控件树。

工具缺失时说明可用的专用模块或手动菜单路径，不以通用操作代替被关闭的功能，不要求用户开放无关模块。

## 查询、执行与核对

1. 先查 tools/list；常规模块可用时用 get_capabilities 读取直接业务模块；get_function_catalog按module/query分页查正式程序集界面声明。
   声明覆盖未打开窗口与模板，不是可调用id，也不执行XAML。get_function_coverage区分标准控件、账号交互和自定义事件，
   slideBusinessCoverage另按实际注册工具与字段统计幻灯片业务接口。用get_slide_capabilities定位直接业务入口；
   未映射声明包含界面交互与待梳理业务，不将声明总数或注册数当成业务完成率。
2. 以 tools/list 为准。“界面操作”模块可单独开放只读查询；invoke_ui_action、set_ui_value要求自身与目标模块启用、当前登录会话和对应功能许可；无需全选。MCP 设置窗口不接受远程操作。
   客户功能模块页左侧功能名只浏览示例，旁边的胶囊开关独立启停，一次点击即保存；右侧提供可复制给AI的自然语言示例，不展示工具说明或数量。未授权开关置灰；示例仅为静态文字，不授予权限。
   优先直接业务工具完成项目、歌词、录制播放、分割和HDP导入导出；其余标准按钮/菜单/参数使用统一适配，
   不需要为每个按钮再安装一个MCP服务或单独增加tool。设置、主题、通知、各种对话框及动态菜单均按真实运行状态发现。
3. list_app_windows读取本程序窗口。get_ui_actions按module/windowId/query分页读取当前控件的id、说明、
   enabled/visible/readable/callable、valueKind、真实选项和账号权限。未打开窗口先通过对应入口打开后重读。
4. get_ui_control(id)复核单个控件。仅使用刚读取的id和stateSha256：invoke_ui_action传confirm=true和
   expectedStateSha256调用原Command/Click；菜单父项展开而不是执行子项。原Command与Click均保留，
   原Checked/SelectionChanged/ValueChanged/TextChanged及绑定负责实际业务。不是坐标点击或反射任意函数。
5. set_ui_value按valueKind传值：string传文本，number传范围内数值，boolean传true/false，selection传options中的index；
   可编辑选择框也接受文本。只读、未显示、禁用、凭据控件保持原状态。不得强制启用、改许可证、改账号或绕过权限。
6. 返回operationId后get_ui_operation查看queued/dispatching/dispatched/failed/cancelled。
   **dispatched只表示调用原入口，businessCompletionVerified始终false**；valueApplied只证明控件值应用，
   不证明保存、播放、导出、计费或设备已完成。继续读取对应业务状态，必要时预览核对。
7. 异步执行前后再次检查原请求会话、窗口、控件、目标模块及业务上下文；未命名且无明确模块归属的写控件关闭；变化或授权失效后重读，不重试旧哈希。
   账号/凭据窗口由用户操作，未授权模块的值和选项隐藏。原生文件选择器由用户完成；明确路径的HDP包用直接接口。
8. 自定义鼠标/键盘事件不是标准按钮，目录明确列出，不通过伪造鼠标位置执行；使用相应直接业务工具或本地交互。
   功能目录不是“所有设备业务已验收”的承诺，异步任务、设备连接和保存结果必须依据实际证据说明。

操作记录最多64条、10分钟，控件id只在当前对象生命周期有效。取消/停止MCP取消尚未调度操作，
已经进入原业务入口的动作按原生命周期处理，不宣称自动撤销。客户只描述目的，AI负责发现、参数与结果核验；
不把技术参数、KEY或整段控件数据要求客户手工填写，也不自动升版、安装、提交或发布程序。
