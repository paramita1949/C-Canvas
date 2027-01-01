using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using ImageColorChanger.Services.Licensing;

namespace ImageColorChanger.Services.Automation
{
    public sealed record CanvasMcpUiDeclaration(string Source, string Owner, string Path, string Name, string Type,
        string Label, string Handler, string Module, bool Manual, string[] Events);

    /// <summary>正式程序集中的界面声明目录，不扫描客户磁盘，不加载或执行XAML。</summary>
    public static class CanvasMcpUiManifest
    {
        private static readonly HashSet<string> Types = new(StringComparer.Ordinal)
            { "Button", "ToggleButton", "RadioButton", "CheckBox", "MenuItem", "TextBox", "PasswordBox", "Slider", "ComboBox", "ListBox", "ListView", "TabControl", "DataGrid" };
        private static readonly string[] EventNames = { "Click", "Checked", "Unchecked", "SelectionChanged", "ValueChanged", "TextChanged", "MouseLeftButtonDown", "PreviewMouseLeftButtonDown", "MouseDown", "MouseDoubleClick" };
        private static readonly Lazy<IReadOnlyList<CanvasMcpUiDeclaration>> Catalog = new(Read);
        public static IReadOnlyList<CanvasMcpUiDeclaration> GetDeclarations() => Catalog.Value;
        public static bool IsAccountSurface(string owner) => Regex.IsMatch(owner ?? "", "Login|Register|ResetPassword|UserManagement|AccountWindow|AuthWindow|Credential|LicenseWindow|ActivationWindow", RegexOptions.IgnoreCase);
        public static bool IsSensitive(string owner, string name, string type) => type == "PasswordBox" || IsAccountSurface(owner) ||
            Regex.IsMatch(name ?? "", "Login|Register|Logout|UserManagement|Account|Activation|ResetPassword|DeviceReset|CanvasMcp", RegexOptions.IgnoreCase) ||
            (type is "TextBox" or "ComboBox") && (Regex.IsMatch(owner ?? "", "AiConfig|AiPlatform|CanvasMcpConnection", RegexOptions.IgnoreCase) ||
            Regex.IsMatch(name ?? "", "Password|Secret|Token|Credential|ApiKey|AccessKey|LicenseKey|Activation|AuthCode|CardKey|Key(TextBox|Box|Input|Text|Entry)|(^|_)(Key|KEY)($|_)", RegexOptions.IgnoreCase));
        public static string Module(string owner, string name)
        {
            string text = (owner ?? "") + "/" + (name ?? "");
            var explicitModule = Regex.Match(owner ?? "", @"@module:([a-z-]+)");
            if (explicitModule.Success) return explicitModule.Groups[1].Value;
            if (IsAccountSurface(owner)) return "account";
            if (Regex.IsMatch(text, "CanvasMcp|AccessKey|ResetKey", RegexOptions.IgnoreCase)) return "connection";
            if (Regex.IsMatch(text, "Caption", RegexOptions.IgnoreCase)) return "caption";
            if (Regex.IsMatch(text, "Ndi", RegexOptions.IgnoreCase)) return "ndi";
            if (Regex.IsMatch(text, "AiAssistant|AiConfig|AiPlatform|BtnAi", RegexOptions.IgnoreCase)) return "ai-panel";
            if (Regex.IsMatch(text, "Lyrics|Song|歌词", RegexOptions.IgnoreCase)) return "lyrics";
            if (Regex.IsMatch(text, "OnlineScore|Shigeben", RegexOptions.IgnoreCase)) return "online-scores";
            if (Regex.IsMatch(text, "StructuredScore|Cscore|ScoreEditor|ScoreSettings", RegexOptions.IgnoreCase)) return "scores";
            if (Regex.IsMatch(text, "NoticeSettings|NoticeComponent|BtnNotice", RegexOptions.IgnoreCase)) return "notice";
            if (Regex.IsMatch(text, "Split|分割", RegexOptions.IgnoreCase)) return "split";
            if (Regex.IsMatch(text, "TextEditor|TextBox|Slide(?!r)|BorderSettings|BackgroundSettings|SpacingSettings|ShadowSettings|TextColorSettings|AnimationSettings", RegexOptions.IgnoreCase)) return "slides";
            if (Regex.IsMatch(text, "Bible", RegexOptions.IgnoreCase)) return "bible";
            if (Regex.IsMatch(text, "MediaPlayer|VideoPlayer|AudioPlayer|BtnVideo|BtnAudio", RegexOptions.IgnoreCase)) return "media";
            if (Regex.IsMatch(text, "Record|Keyframe|Composite|ScriptEdit|BtnPlay|PauseResume", RegexOptions.IgnoreCase)) return "transport";
            if (Regex.IsMatch(text, "Projection|ScreenSelector", RegexOptions.IgnoreCase)) return "projection";
            if (Regex.IsMatch(text, "Import|Export|Transfer|Update|Rollback", RegexOptions.IgnoreCase)) return "transfer";
            if (Regex.IsMatch(text, "Settings|Theme|Color|Font|Zoom", RegexOptions.IgnoreCase)) return "settings";
            return "application";
        }
        public static string[] RequiredModules(string owner, string name)
        {
            var modules = new HashSet<string>(StringComparer.Ordinal) { "ui-actions" };
            foreach (Match match in Regex.Matches(owner ?? "", @"@module:([a-z-]+)")) modules.Add(match.Groups[1].Value);
            string module = Module(owner, name);
            modules.Add(module switch { "notice" => "slides", "settings" => "application", _ => module });
            foreach (var feature in Features(owner, name))
            {
                // 文本编辑使用 Slides 许可，但其目标开关是 text-editor，不要求另勾 slides。
                if (feature == PremiumFeature.Slides && modules.Contains("text-editor")) continue;
                modules.Add(feature switch
                { PremiumFeature.Slides => "slides", PremiumFeature.SplitImage => "split", PremiumFeature.Lyrics => "lyrics",
                  PremiumFeature.Ndi => "ndi", PremiumFeature.LiveCaption => "caption", PremiumFeature.AiPanel => "ai-panel", _ => "application" });
            }
            if (Regex.IsMatch(name ?? "", "BtnProjection|BtnUpdateProjection|BtnLockProjection|ScreenSelector|ProjectionScreen", RegexOptions.IgnoreCase)) modules.Add("projection");
            return modules.OrderBy(value => value, StringComparer.Ordinal).ToArray();
        }
        public static PremiumFeature[] Features(string owner, string name)
        {
            var features = new HashSet<PremiumFeature>();
            foreach (Match match in Regex.Matches(owner ?? "", @"@module:([a-z-]+)"))
            {
                switch (match.Groups[1].Value)
                {
                    case "slides": case "text-editor": case "notice": features.Add(PremiumFeature.Slides); break;
                    case "lyrics": features.Add(PremiumFeature.Lyrics); break;
                    case "split": features.Add(PremiumFeature.SplitImage); break;
                    case "ndi": features.Add(PremiumFeature.Ndi); break;
                    case "caption": features.Add(PremiumFeature.LiveCaption); break;
                    case "ai-panel": features.Add(PremiumFeature.AiPanel); break;
                }
            }
            foreach (var feature in Enum.GetValues<PremiumFeature>())
                if ((owner ?? "").Contains("@feature:" + feature, StringComparison.Ordinal)) features.Add(feature);
            switch (Module(owner, name))
            {
                case "slides": case "notice": features.Add(PremiumFeature.Slides); break;
                case "text-editor": features.Add(PremiumFeature.Slides); break;
                case "lyrics": features.Add(PremiumFeature.Lyrics); break;
                case "split": features.Add(PremiumFeature.SplitImage); break;
                case "ndi": features.Add(PremiumFeature.Ndi); break;
                case "caption": features.Add(PremiumFeature.LiveCaption); break;
                case "ai-panel": features.Add(PremiumFeature.AiPanel); break;
            }
            // 模块祖先叠加检查，不依赖显示文案或客户参数中的授权声明。
            if ((owner ?? "").Contains("TextEditor", StringComparison.OrdinalIgnoreCase)) features.Add(PremiumFeature.Slides);
            if ((owner ?? "").Contains("Lyrics", StringComparison.OrdinalIgnoreCase)) features.Add(PremiumFeature.Lyrics);
            if (((owner ?? "") + name).Contains("Caption", StringComparison.OrdinalIgnoreCase) && ((owner ?? "") + name).Contains("Ndi", StringComparison.OrdinalIgnoreCase))
            { features.Add(PremiumFeature.LiveCaption); features.Add(PremiumFeature.Ndi); }
            return features.OrderBy(f => f).ToArray();
        }
        private static IReadOnlyList<CanvasMcpUiDeclaration> Read()
        {
            var assembly = typeof(CanvasMcpUiManifest).Assembly; var entries = new List<CanvasMcpUiDeclaration>();
            foreach (string resource in assembly.GetManifestResourceNames().Where(n => n.StartsWith("CanvasCast.McpUi.", StringComparison.Ordinal)).OrderBy(n => n, StringComparer.Ordinal))
            {
                using var stream = assembly.GetManifestResourceStream(resource);
                using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 4 * 1024 * 1024 });
                var document = XDocument.Load(reader);
                string owner = document.Root?.Attributes().FirstOrDefault(a => a.Name.LocalName == "Class")?.Value ?? resource;
                int index = 0;
                foreach (var element in document.Descendants())
                {
                    string type = element.Name.LocalName; var events = element.Attributes().Where(a => EventNames.Contains(a.Name.LocalName)).ToArray();
                    if (!Types.Contains(type) && events.Length == 0) continue;
                    string name = element.Attributes().FirstOrDefault(a => a.Name.LocalName == "Name")?.Value ?? "";
                    string label = element.Attributes().FirstOrDefault(a => a.Name.LocalName is "Content" or "Header" or "ToolTip")?.Value ?? name;
                    if (label.StartsWith("{", StringComparison.Ordinal)) label = name;
                    string handler = string.Join(",", events.Select(a => a.Value));
                    string scopedOwner = owner;
                    foreach (var ancestor in element.AncestorsAndSelf())
                    {
                        string module = ancestor.Attributes().FirstOrDefault(a => a.Name.LocalName == "CanvasMcpUiActionService.RequiredModule")?.Value;
                        if (!string.IsNullOrWhiteSpace(module)) scopedOwner += "/@module:" + module;
                    }
                    entries.Add(new(resource, scopedOwner, (index++).ToString(System.Globalization.CultureInfo.InvariantCulture), name, type,
                        label, handler, Module(scopedOwner, name + "/" + handler), IsSensitive(scopedOwner, name, type), events.Select(a => a.Name.LocalName).ToArray()));
                }
            }
            return entries.AsReadOnly();
        }
    }
}
