using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using ImageColorChanger.Services.Licensing;
using WpfWindow = System.Windows.Window;
using WpfTextBox = System.Windows.Controls.TextBox;
using WpfButtonBase = System.Windows.Controls.Primitives.ButtonBase;
using Panel = System.Windows.Controls.Panel;
using UserControl = System.Windows.Controls.UserControl;
using ComboBox = System.Windows.Controls.ComboBox;
using RadioButton = System.Windows.Controls.RadioButton;

namespace ImageColorChanger.Services.Automation
{
    /// <summary>本程序的语义控件适配。只调用原Command/Click/绑定，不读取坐标，不强制启用或反射执行任意函数。</summary>
    public sealed class CanvasMcpUiActionService
    {
        public static readonly DependencyProperty RequiredFeaturesProperty = DependencyProperty.RegisterAttached("CanvasMcpRequiredFeatures", typeof(PremiumFeature[]), typeof(CanvasMcpUiActionService), new PropertyMetadata(null));
        public static readonly DependencyProperty RequiredModuleProperty = DependencyProperty.RegisterAttached("RequiredModule", typeof(string), typeof(CanvasMcpUiActionService), new PropertyMetadata(null));
        public static void SetRequiredModule(DependencyObject target, string module) => target.SetValue(RequiredModuleProperty, module);
        public static string GetRequiredModule(DependencyObject target) => (string)target.GetValue(RequiredModuleProperty);
        public static void SetRequiredFeatures(DependencyObject target, params PremiumFeature[] features) => target.SetValue(RequiredFeaturesProperty, features.Distinct().ToArray());
        private sealed class Identity { public string Id { get; } = Guid.NewGuid().ToString("N"); }
        private sealed record Target(WeakReference<FrameworkElement> Element, WeakReference<WpfWindow> Window, string Scope);
        private sealed class Operation
        {
            public string Id = Guid.NewGuid().ToString("N"), ControlId, Phase = "queued", Error;
            public string AccountSessionId;
            public bool? ValueApplied; public DateTime Created = DateTime.UtcNow;
        }
        private readonly Func<IReadOnlyList<WpfWindow>> _windows;
        private readonly Func<PremiumFeature, FeatureGateResult> _authorize;
        private readonly Func<object> _context;
        private readonly Func<bool> _canWrite;
        private readonly Func<object> _businessCoverage;
        private readonly Func<string> _sessionIdentity;
        private readonly Func<string, bool> _moduleEnabled;
        private readonly ConditionalWeakTable<DependencyObject, Identity> _identities = new();
        private readonly Dictionary<string, Target> _targets = new(StringComparer.Ordinal);
        private readonly Dictionary<string, Operation> _operations = new(StringComparer.Ordinal);
        public CanvasMcpUiActionService(Func<IReadOnlyList<WpfWindow>> windows, Func<PremiumFeature, FeatureGateResult> authorize, Func<object> context, Func<bool> canWrite = null, Func<object> businessCoverage = null,
            Func<string> sessionIdentity = null, Func<string, bool> moduleEnabled = null)
        { _canWrite = canWrite; _businessCoverage = businessCoverage; _sessionIdentity = sessionIdentity; _moduleEnabled = moduleEnabled; _windows = windows; _authorize = authorize; _context = context; }
        private string RequireSession()
        {
            string session = _sessionIdentity?.Invoke();
            if (string.IsNullOrWhiteSpace(session)) throw new UnauthorizedAccessException("请先登录后使用 MCP。");
            return session;
        }
        private bool ModulesAllowed(string scope, string key) => CanvasMcpUiManifest.RequiredModules(scope, key).All(module => _moduleEnabled?.Invoke(module) == true);
        private string Id(DependencyObject item) => _identities.GetValue(item, _ => new Identity()).Id;
        private static string Short(string text, int max = 200) => string.IsNullOrEmpty(text) ? "" : text[..Math.Min(max, text.Length)];
        private static string Label(object item)
        {
            if (item is string text) return Short(text);
            if (item is TextBlock block) return Short(block.Text);
            if (item is AccessText access) return Short(access.Text);
            if (item is FrameworkElement element)
            {
                string label = AutomationProperties.GetName(element); if (!string.IsNullOrWhiteSpace(label)) return Short(label);
                if (element is HeaderedContentControl header) return Label(header.Header);
                if (element is ContentControl content && !ReferenceEquals(content.Content, item)) return Label(content.Content);
                if (element is Panel panel) return Short(string.Join(" ", panel.Children.OfType<FrameworkElement>().Select(Label).Where(s => s.Length > 0)));
                return Short(element.Name);
            }
            // 只读已知的显示名称，不接受客户端指定反射路径。
            foreach (string name in new[] { "DisplayName", "Name", "Title", "Label" })
            {
                var property = item?.GetType().GetProperty(name);
                if (property?.PropertyType == typeof(string) && property.GetIndexParameters().Length == 0) return Short((string)property.GetValue(item));
            }
            return Short(item?.ToString());
        }
        private static IEnumerable<DependencyObject> Children(DependencyObject item)
        {
            if (item is Visual or Visual3D)
                for (int i = 0; i < VisualTreeHelper.GetChildrenCount(item); i++) yield return VisualTreeHelper.GetChild(item, i);
            if (item is FrameworkElement or FrameworkContentElement)
                foreach (object child in LogicalTreeHelper.GetChildren(item)) if (child is DependencyObject dependency) yield return dependency;
            if (item is MenuItem menu) foreach (var child in menu.Items.OfType<DependencyObject>()) yield return child;
            if (item is FrameworkElement element && element.ContextMenu?.IsOpen == true) yield return element.ContextMenu;
            if (item is Popup popup && popup.IsOpen && popup.Child != null) yield return popup.Child;
        }
        private static IEnumerable<FrameworkElement> Walk(DependencyObject root)
        {
            var seen = new HashSet<DependencyObject>(ReferenceEqualityComparer.Instance); var queue = new Queue<DependencyObject>(); queue.Enqueue(root);
            while (queue.Count > 0)
            {
                var current = queue.Dequeue(); if (!seen.Add(current)) continue;
                if (seen.Count > 20000) throw new InvalidOperationException("界面节点超过读取上限，请关闭无关窗口后重试。");
                if (current is FrameworkElement element) yield return element;
                foreach (var child in Children(current)) queue.Enqueue(child);
            }
        }
        private static string Scope(FrameworkElement element, WpfWindow window)
        {
            var parts = new List<string> { window.GetType().Name }; DependencyObject current = element;
            var seen = new HashSet<DependencyObject>(ReferenceEqualityComparer.Instance);
            while (current != null && seen.Add(current))
            {
                if (GetRequiredModule(current) is string module && !string.IsNullOrWhiteSpace(module)) parts.Add("@module:" + module);
                if (current.GetValue(RequiredFeaturesProperty) is PremiumFeature[] requirements)
                    foreach (var feature in requirements) parts.Add("@feature:" + feature);
                if (current is UserControl user) parts.Add(user.GetType().Name);
                if (current is FrameworkElement row && row.DataContext is ImageColorChanger.UI.ProjectTreeItem item)
                {
                    if (item.Type is ImageColorChanger.UI.TreeItemType.Project or ImageColorChanger.UI.TreeItemType.TextProject) parts.Add("TextEditor");
                    if (item.Type is ImageColorChanger.UI.TreeItemType.LyricsSong or ImageColorChanger.UI.TreeItemType.LyricsGroup) parts.Add("Lyrics");
                }
                if (current is ContextMenu menu && menu.PlacementTarget != null)
                { parts.Add((menu.PlacementTarget as FrameworkElement)?.Name ?? ""); current = menu.PlacementTarget; continue; }
                if (current is Popup popup && popup.PlacementTarget != null)
                { parts.Add((popup.PlacementTarget as FrameworkElement)?.Name ?? ""); current = popup.PlacementTarget; continue; }
                current = current is Visual or Visual3D ? VisualTreeHelper.GetParent(current) ?? LogicalTreeHelper.GetParent(current) : LogicalTreeHelper.GetParent(current);
            }
            return string.Join("/", parts);
        }
        private static bool Supported(FrameworkElement element) => element is WpfButtonBase or MenuItem or WpfTextBox or Slider or Selector or PasswordBox;
        private static string SensitivityType(FrameworkElement element) => element is PasswordBox ? "PasswordBox" : element is WpfTextBox ? "TextBox" : element is ComboBox ? "ComboBox" : element.GetType().Name;
        private void Collect()
        {
            var windows = _windows(); var seen = new HashSet<FrameworkElement>(ReferenceEqualityComparer.Instance);
            void Add(FrameworkElement element, WpfWindow window)
            { if (Supported(element) && seen.Add(element)) _targets[Id(element)] = new(new(element), new(window), Scope(element, window)); }
            foreach (var window in windows)
            {
                if (CanvasMcpUiManifest.IsAccountSurface(window.GetType().Name)) continue;
                foreach (var element in Walk(window)) Add(element, window);
            }
            // 动态创建且未挂在ContextMenu属性上的弹出菜单，同样通过真实PlacementTarget归属本程序。
            foreach (var source in PresentationSource.CurrentSources.OfType<PresentationSource>().ToArray())
            {
                if (source.RootVisual == null) continue;
                foreach (var menu in Walk(source.RootVisual).OfType<ContextMenu>().Where(m => m.IsOpen))
                {
                    var owner = WpfWindow.GetWindow(menu.PlacementTarget);
                    if (owner == null || !windows.Contains(owner) || CanvasMcpUiManifest.IsAccountSurface(owner.GetType().Name)) continue;
                    foreach (var child in Walk(menu)) Add(child, owner);
                }
            }
            foreach (string key in _targets.Where(pair => !pair.Value.Element.TryGetTarget(out _) || !pair.Value.Window.TryGetTarget(out var owner) || !windows.Contains(owner)).Select(p => p.Key).ToArray()) _targets.Remove(key);
            foreach (string key in _operations.Where(p => DateTime.UtcNow - p.Value.Created > TimeSpan.FromMinutes(10)).Select(p => p.Key).ToArray()) _operations.Remove(key);
        }
        private (FrameworkElement Element, WpfWindow Window, string Scope) Resolve(string id)
        {
            Collect();
            if (!_targets.TryGetValue(id, out var target) || !target.Element.TryGetTarget(out var element) || !target.Window.TryGetTarget(out var window))
                throw new InvalidOperationException("控件已变化或窗口已关闭，请重新读取界面操作。");
            return (element, window, target.Scope);
        }
        private static string Kind(FrameworkElement element) => element switch
        { PasswordBox => "secret", ComboBox { IsEditable: true } => "selectionOrText", Selector => "selection", Slider => "number", ToggleButton => "boolean", WpfTextBox => "string", MenuItem { IsCheckable: true } => "boolean", _ => "action" };
        private static object Value(FrameworkElement element) => element switch
        { WpfTextBox text => text.Text, ComboBox { IsEditable: true } combo => combo.Text, Selector selector => selector.SelectedIndex, Slider slider => slider.Value,
            ToggleButton toggle => toggle.IsChecked, MenuItem menu when menu.IsCheckable => menu.IsChecked, _ => null };
        private object Describe(FrameworkElement element, WpfWindow window, string scope)
        {
            string session = RequireSession();
            bool sensitive = CanvasMcpUiManifest.IsSensitive(scope, element.Name, SensitivityType(element));
            var declaration = CanvasMcpUiManifest.GetDeclarations().FirstOrDefault(d => d.Name.Length > 0 && d.Name == element.Name && scope.Contains(d.Owner.Split('/')[0].Split('.').Last(), StringComparison.Ordinal));
            string key = element.Name + "/" + declaration?.Handler;
            var features = CanvasMcpUiManifest.Features(scope, key);
            var access = features.Select(CheckAccess).ToArray();
            bool identified = !string.IsNullOrWhiteSpace(element.Name) || scope.Contains("@module:", StringComparison.Ordinal);
            bool readable = identified && !sensitive && access.All(a => a.IsAllowed) && ModulesAllowed(scope, key);
            bool enabled = element.IsEnabled && window.IsEnabled; bool visible = element.IsVisible && window.IsVisible;
            var state = new
            { id = Id(element), windowId = Id(window), owner = scope, name = element.Name, type = element.GetType().Name,
                module = CanvasMcpUiManifest.Module(scope, key), label = !readable ? declaration?.Label ?? element.Name : (Label(element).Length > 0 ? Label(element) : declaration?.Label ?? element.Name),
                enabled, visible, readable, manual = sensitive, accountSessionHash = CanvasMcpActionArguments.Hash(session), valueKind = Kind(element), value = readable ? Value(element) : null,
                readOnly = element is WpfTextBox box && box.IsReadOnly,
                minimum = element is Slider slider ? (double?)slider.Minimum : null, maximum = element is Slider range ? (double?)range.Maximum : null,
                options = !readable ? null : element is Selector selector ? selector.Items.Cast<object>().Select((item, index) => new { index, label = Label(item) }).ToArray() : null,
                hasSubmenu = element is MenuItem menu && menu.HasItems,
                requiredFeatures = features.Select(f => f.ToString()).ToArray(), authorization = access,
                callable = readable && enabled && visible,
                businessContext = _context() };
            return new { state, stateSha256 = CanvasMcpActionArguments.Hash(state) };
        }
        public object Windows()
        {
            RequireSession();
            return _windows().Where(window => !CanvasMcpUiManifest.IsAccountSurface(window.GetType().Name)).Select(window => new
            { id = Id(window), type = window.GetType().Name, title = window.Title, visible = window.IsVisible, enabled = window.IsEnabled, requiresUser = false }).ToArray();
        }
        public object Actions(JsonElement args)
        {
            RequireSession();
            Collect(); string query = CanvasMcpArguments.GetOptionalString(args, "query"), module = CanvasMcpArguments.GetOptionalString(args, "module"), windowId = CanvasMcpArguments.GetOptionalString(args, "windowId");
            int offset = CanvasMcpActionArguments.OptionalInt(args, "offset", 0, 0, int.MaxValue), limit = CanvasMcpActionArguments.OptionalInt(args, "limit", 100, 1, 200);
            var rows = _targets.Select(pair =>
            { pair.Value.Element.TryGetTarget(out var element); pair.Value.Window.TryGetTarget(out var window); return element == null || window == null ? (JsonElement?)null : JsonSerializer.SerializeToElement(Describe(element, window, pair.Value.Scope), CanvasMcpJsonRpcRouter.JsonOptions); })
                .Where(row => row.HasValue).Select(row => row.Value).Where(row => row.GetProperty("state").GetProperty("readable").GetBoolean() && (module.Length == 0 || row.GetProperty("state").GetProperty("module").GetString() == module) &&
                    (windowId.Length == 0 || row.GetProperty("state").GetProperty("windowId").GetString() == windowId) &&
                    (query.Length == 0 || row.GetProperty("state").GetProperty("label").GetString().Contains(query, StringComparison.OrdinalIgnoreCase) || row.GetProperty("state").GetProperty("name").GetString().Contains(query, StringComparison.OrdinalIgnoreCase))).OrderBy(row => row.GetProperty("state").GetProperty("id").GetString(), StringComparer.Ordinal).ToArray();
            return new { actions = rows.Skip(offset).Take(limit).ToArray(), total = rows.Length, offset, nextOffset = offset + limit < rows.Length ? (int?)(offset + limit) : null };
        }
        public object Control(string id)
        {
            RequireSession(); var target = Resolve(id);
            if (CanvasMcpUiManifest.IsSensitive(target.Scope, target.Element.Name, SensitivityType(target.Element)) || !ModulesAllowed(target.Scope, target.Element.Name))
                throw new UnauthorizedAccessException("该控件需在本地界面操作或开放对应模块。");
            return Describe(target.Element, target.Window, target.Scope);
        }
        public object Declarations(JsonElement args)
        {
            RequireSession();
            string module = CanvasMcpArguments.GetOptionalString(args, "module"), query = CanvasMcpArguments.GetOptionalString(args, "query");
            int offset = CanvasMcpActionArguments.OptionalInt(args, "offset", 0, 0, int.MaxValue), limit = CanvasMcpActionArguments.OptionalInt(args, "limit", 100, 1, 200);
            var rows = CanvasMcpUiManifest.GetDeclarations().Where(d => !d.Manual && !CanvasMcpUiManifest.IsSensitive(d.Owner, d.Name, d.Type) &&
                ModulesAllowed(d.Owner, d.Name + "/" + d.Handler) && CanvasMcpUiManifest.Features(d.Owner, d.Name + "/" + d.Handler).All(feature => CheckAccess(feature).IsAllowed) && (module.Length == 0 || d.Module == module) &&
                (query.Length == 0 || (d.Label + d.Name + d.Handler).Contains(query, StringComparison.OrdinalIgnoreCase))).ToArray();
            return new { declarations = rows.Skip(offset).Take(limit).ToArray(), total = rows.Length, offset, nextOffset = offset + limit < rows.Length ? (int?)(offset + limit) : null,
                note = "声明项不是运行时控件id；先打开对应功能，再get_ui_actions读取真实id。账号及凭据项由用户操作。" };
        }
        public object Coverage()
        {
            RequireSession();
            var rows = CanvasMcpUiManifest.GetDeclarations().Where(d => !d.Manual && !CanvasMcpUiManifest.IsSensitive(d.Owner, d.Name, d.Type) &&
                ModulesAllowed(d.Owner, d.Name + "/" + d.Handler) && CanvasMcpUiManifest.Features(d.Owner, d.Name + "/" + d.Handler).All(feature => CheckAccess(feature).IsAllowed)).ToArray();
            return new { sourceCount = rows.Select(d => d.Source).Distinct().Count(), declarations = rows.Length,
                modules = rows.GroupBy(d => d.Module).Select(group => new { module = group.Key, count = group.Count() }).ToArray(),
                standard = rows.Count(d => new[] { "Button", "ToggleButton", "RadioButton", "CheckBox", "MenuItem", "TextBox", "Slider", "ComboBox", "ListBox", "ListView", "TabControl", "DataGrid" }.Contains(d.Type) && !d.Manual),
                manual = rows.Count(d => d.Manual || d.Type == "PasswordBox"),
                customEvents = rows.Count(d => !new[] { "Button", "ToggleButton", "RadioButton", "CheckBox", "MenuItem", "TextBox", "PasswordBox", "Slider", "ComboBox", "ListBox", "ListView", "TabControl", "DataGrid" }.Contains(d.Type)),
                slideBusinessCoverage = _businessCoverage?.Invoke(), businessCompletionVerified = false,
                note = "声明数量仅统计界面入口；幻灯片业务覆盖另按实际工具和字段检查。动态窗口按运行时发现，调用原事件不等于异步业务已完成。" };
        }
        private void Validate(FrameworkElement element, WpfWindow window, string scope, JsonElement args)
        {
            RequireSession();
            scope = Scope(element, window);
            if (string.IsNullOrWhiteSpace(element.Name) && !scope.Contains("@module:", StringComparison.Ordinal))
                throw new UnauthorizedAccessException("该控件尚未声明功能归属，请在本地界面操作。");
            if (_canWrite?.Invoke() == false) throw new InvalidOperationException("模块设置已更改，界面写操作已停用。");
            if (!ModulesAllowed(scope, element.Name + "/" + CanvasMcpUiManifest.GetDeclarations().FirstOrDefault(d => d.Name == element.Name && scope.Contains(d.Owner.Split('/')[0].Split('.').Last(), StringComparison.Ordinal))?.Handler))
                throw new UnauthorizedAccessException("对应功能模块已关闭。");
            if (CanvasMcpUiManifest.IsSensitive(scope, element.Name, SensitivityType(element))) throw new InvalidOperationException("账号或凭据控件需要用户在程序内操作。");
            if (!element.IsEnabled || !window.IsEnabled || !element.IsVisible || !window.IsVisible) throw new InvalidOperationException("控件当前未显示或已禁用，请先打开对应功能并核对账号权限。");
            foreach (var feature in CanvasMcpUiManifest.Features(scope, element.Name + "/" + CanvasMcpUiManifest.GetDeclarations().FirstOrDefault(d => d.Name == element.Name && scope.Contains(d.Owner.Split('/')[0].Split('.').Last(), StringComparison.Ordinal))?.Handler))
            { var access = CheckAccess(feature); if (!access.IsAllowed) throw new InvalidOperationException(access.UserMessage); }
            var snapshot = JsonSerializer.SerializeToElement(Describe(element, window, scope), CanvasMcpJsonRpcRouter.JsonOptions);
            if (!string.Equals(CanvasMcpArguments.GetRequiredString(args, "expectedStateSha256"), snapshot.GetProperty("stateSha256").GetString(), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("控件或业务上下文已变化，请重新读取后操作。");
        }
        private void RecheckTargetPermissions(FrameworkElement element, WpfWindow window)
        {
            RequireSession();
            string scope = Scope(element, window);
            var declaration = CanvasMcpUiManifest.GetDeclarations().FirstOrDefault(d => d.Name.Length > 0 && d.Name == element.Name &&
                scope.Contains(d.Owner.Split('/')[0].Split('.').Last(), StringComparison.Ordinal));
            string key = element.Name + "/" + declaration?.Handler;
            if (_canWrite?.Invoke() != true || !ModulesAllowed(scope, key) ||
                CanvasMcpUiManifest.Features(scope, key).Any(feature => !CheckAccess(feature).IsAllowed))
                throw new UnauthorizedAccessException("对应模块或功能许可已变化。");
        }
        private FeatureGateResult CheckAccess(PremiumFeature feature)
        {
            try { return _authorize?.Invoke(feature) ?? new FeatureGateResult(false, feature.ToString(), "authorization_unavailable", "权限服务尚未就绪。", null, false); }
            catch { return new FeatureGateResult(false, feature.ToString(), "authorization_unavailable", "权限检查未完成，请在程序中核对登录状态。", null, false); }
        }
        private static void Command(ICommand command, object parameter, IInputElement target)
        {
            if (command is RoutedCommand routed) { if (!routed.CanExecute(parameter, target)) throw new InvalidOperationException("当前命令尚未启用。"); routed.Execute(parameter, target); }
            else { if (!command.CanExecute(parameter)) throw new InvalidOperationException("当前命令尚未启用。"); command.Execute(parameter); }
        }
        private static void Click(FrameworkElement element, bool toggle = true)
        {
            if (element is MenuItem menu)
            {
                if (menu.HasItems) { menu.SetCurrentValue(MenuItem.IsSubmenuOpenProperty, true); return; }
                if (toggle && menu.IsCheckable) menu.SetCurrentValue(MenuItem.IsCheckedProperty, !menu.IsChecked);
                menu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, menu));
                if (menu.Command != null) Command(menu.Command, menu.CommandParameter, menu.CommandTarget ?? menu);
            }
            else if (element is WpfButtonBase button)
            {
                if (toggle && button is ToggleButton check) check.SetCurrentValue(ToggleButton.IsCheckedProperty, button is RadioButton ? true : check.IsChecked != true);
                button.RaiseEvent(new RoutedEventArgs(WpfButtonBase.ClickEvent, button));
                if (button.Command != null) Command(button.Command, button.CommandParameter, button.CommandTarget ?? button);
            }
            else throw new ArgumentException("该控件是参数，请使用set_ui_value。");
        }
        private static bool SetValue(FrameworkElement element, JsonElement value)
        {
            DependencyProperty property; object requested;
            if (element is WpfTextBox box)
            {
                if (box.IsReadOnly || value.ValueKind != JsonValueKind.String) throw new ArgumentException("文本框只读或值类型不符。");
                string text = value.GetString(); if (text.Length > 50000 || box.MaxLength > 0 && text.Length > box.MaxLength) throw new ArgumentException("文本超过控件长度上限。");
                property = WpfTextBox.TextProperty; requested = text;
            }
            else if (element is ComboBox combo && combo.IsEditable && value.ValueKind == JsonValueKind.String)
            { property = ComboBox.TextProperty; requested = value.GetString(); if (((string)requested).Length > 50000) throw new ArgumentException("文本过长。"); }
            else if (element is Selector selector)
            {
                if (!value.TryGetInt32(out int index) || index < 0 || index >= selector.Items.Count) throw new ArgumentException("请使用真实选项索引。");
                property = Selector.SelectedIndexProperty; requested = index;
            }
            else if (element is Slider slider)
            {
                if (!value.TryGetDouble(out double number) || !double.IsFinite(number) || number < slider.Minimum || number > slider.Maximum) throw new ArgumentException("数值应在控件范围内。");
                property = RangeBase.ValueProperty; requested = number;
            }
            else if (element is ToggleButton toggle)
            {
                if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False) && !(toggle.IsThreeState && value.ValueKind == JsonValueKind.Null)) throw new ArgumentException("开关请使用布尔值。");
                bool? checkedValue = value.ValueKind == JsonValueKind.Null ? null : value.GetBoolean();
                if (toggle.IsChecked != checkedValue) { toggle.SetCurrentValue(ToggleButton.IsCheckedProperty, checkedValue); Click(toggle, false); }
                return toggle.IsChecked == checkedValue;
            }
            else if (element is MenuItem menu && menu.IsCheckable)
            {
                if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw new ArgumentException("开关请使用布尔值。");
                bool requestedValue = value.GetBoolean(); if (menu.IsChecked != requestedValue) { menu.SetCurrentValue(MenuItem.IsCheckedProperty, requestedValue); Click(menu, false); } return menu.IsChecked == requestedValue;
            }
            else throw new ArgumentException("该控件没有可写参数。");
            element.SetCurrentValue(property, requested); BindingOperations.GetBindingExpression(element, property)?.UpdateSource();
            return Equals(element.GetValue(property), requested);
        }
        public object Queue(JsonElement args, bool setValue, CancellationToken ct, string expectedSessionId = null, Action recheck = null)
        {
            ct.ThrowIfCancellationRequested(); CanvasMcpActionArguments.Confirm(args);
            recheck?.Invoke();
            string originalSession = expectedSessionId ?? RequireSession();
            if (RequireSession() != originalSession) throw new UnauthorizedAccessException("登录会话已变化。");
            string id = CanvasMcpArguments.GetRequiredString(args, "id"); var target = Resolve(id); Validate(target.Element, target.Window, target.Scope, args);
            if (setValue && !args.TryGetProperty("value", out _)) throw new ArgumentException("缺少value。");
            if (_operations.Count >= 64) throw new InvalidOperationException("操作记录已达上限，请等待旧记录过期。");
            var operation = new Operation { ControlId = id, AccountSessionId = originalSession }; _operations.Add(operation.Id, operation);
            var frozen = args.Clone(); var elementRef = new WeakReference<FrameworkElement>(target.Element); var windowRef = new WeakReference<WpfWindow>(target.Window);
            target.Element.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                try
                {
                    ct.ThrowIfCancellationRequested();
                    recheck?.Invoke();
                    if (RequireSession() != operation.AccountSessionId) throw new UnauthorizedAccessException("登录会话已变化。");
                    if (!elementRef.TryGetTarget(out var element) || !windowRef.TryGetTarget(out var window) || !_windows().Contains(window)) throw new InvalidOperationException("控件已关闭。");
                    Validate(element, window, target.Scope, frozen); operation.Phase = "dispatching";
                    ct.ThrowIfCancellationRequested(); recheck?.Invoke();
                    RecheckTargetPermissions(element, window);
                    if (setValue) operation.ValueApplied = SetValue(element, frozen.GetProperty("value")); else Click(element);
                    recheck?.Invoke();
                    RecheckTargetPermissions(element, window);
                    if (RequireSession() != operation.AccountSessionId) throw new UnauthorizedAccessException("登录会话已变化。");
                    operation.Phase = "dispatched";
                }
                catch (OperationCanceledException) { operation.Phase = "cancelled"; }
                catch (Exception ex) { operation.Phase = "failed"; operation.Error = ex.GetType().Name; }
            }));
            return OperationState(operation);
        }
        private static object OperationState(Operation operation) => new { operationId = operation.Id, controlId = operation.ControlId, phase = operation.Phase,
            valueApplied = operation.ValueApplied, errorType = operation.Error, businessCompletionVerified = false,
            note = "排队和dispatched表示原界面入口已调用；异步保存/设备/识别需读取业务状态或预览确认，原生文件选择与账号对话框由用户完成。" };
        public object GetOperation(string id)
        { string session = RequireSession(); Collect(); if (!_operations.TryGetValue(id, out var operation) || operation.AccountSessionId != session) throw new ArgumentException("操作记录不存在或已过期。"); return new { operation = OperationState(operation), windows = Windows() }; }
    }
}
