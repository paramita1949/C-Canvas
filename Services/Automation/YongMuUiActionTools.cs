using System.Collections.Generic;
using static ImageColorChanger.Services.Automation.YongMuMcpSchema;

namespace ImageColorChanger.Services.Automation
{
    public static class YongMuUiActionTools
    {
        public static IReadOnlyList<CanvasMcpToolDefinition> GetDefinitions()
        {
            var list = new Dictionary<string, object> { ["module"] = StringProperty("可选功能模块"), ["windowId"] = StringProperty("可选程序窗口id"),
                ["query"] = StringProperty("名称/功能关键词"), ["offset"] = NumberProperty("默认0"), ["limit"] = NumberProperty("1–200，默认100") };
            var target = new Dictionary<string, object> { ["id"] = StringProperty("刚读取的运行时控件id"),
                ["expectedStateSha256"] = StringProperty("当前控件stateSha256，包含窗口和业务上下文"), ["confirm"] = BooleanProperty("用户明确要求此操作时为true") };
            var set = new Dictionary<string, object>(target) { ["value"] = new Dictionary<string, object> { ["description"] = "按当前valueKind传string/number/boolean；ComboBox传实际选项索引" } };
            return new[]
            {
                Tool("get_function_catalog", "读取正式程序集全部界面功能声明（包含未打开窗口、模板和需用户操作项），不加载XAML、不扫描磁盘。运行中控件用get_ui_actions。", list, readOnly: true),
                Tool("get_function_coverage", "读取界面声明与通用按钮/菜单/参数适配覆盖情况，区分声明目录、运行时可调用和用户交互。", readOnly: true),
                Tool("list_app_windows", "读取本程序当前窗口与可见状态；账号窗口只报告需用户操作，不读取凭据。", readOnly: true),
                Tool("get_ui_actions", "读取本程序当前按钮/菜单与参数控件的语义描述、真实状态、值类型、选项、账号权限和调用id；包括打开的动态菜单与设置窗口。", list, readOnly: true),
                Tool("get_ui_control", "读取一个当前运行时控件，操作前复核状态。", new Dictionary<string, object> { ["id"] = StringProperty("控件id") }, new[] { "id" }, readOnly: true),
                Tool("invoke_ui_action", "调用当前按钮/菜单的原Command或Click事件，不模拟坐标，不强制启用控件；展开菜单也使用此接口。返回排队操作id，不宣称异步业务已完成。", target, new[] { "id", "expectedStateSha256", "confirm" }),
                Tool("set_ui_value", "按实际类型设置当前文本/数值/选项/开关，触发原绑定和事件；只读、凭据、禁用或未显示控件保持原状态。返回值应用与业务完成分开的结果。", set, new[] { "id", "expectedStateSha256", "confirm", "value" }),
                Tool("get_ui_operation", "读取排队的原界面操作状态及当前窗口；dispatched只代表调用原业务入口，仍需读取业务状态/预览核验。", new Dictionary<string, object> { ["operationId"] = StringProperty("操作id") }, new[] { "operationId" }, readOnly: true)
            };
        }
    }
}
