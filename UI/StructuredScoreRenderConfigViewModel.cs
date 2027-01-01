using System;
using System.Text.Json;
using System.Collections.Generic;
using System.Linq;
using ImageColorChanger.Services.OnlineScores;

namespace ImageColorChanger.UI
{
    /// <summary>只管理编辑草稿；无文件/投影回调，不决定切点。</summary>
    public sealed class StructuredScoreRenderConfigViewModel
    {
        private readonly StructuredScoreRenderStyle original;
        private readonly string scorePath;
        private StructuredScoreRenderStyle draft;
        private readonly Dictionary<string,string> errors=new();
        public StructuredScoreRenderStyle Draft => draft?.Clone();
        public StructuredScoreRenderStyle DisplayStyle => Draft ?? Core.ConfigManager.Instance.GetStructuredScoreFolderRenderStyle(scorePath);
        public StructuredScoreLayout PresentationLayout { get; private set; }
        public bool CanEditLayout => PresentationLayout!=StructuredScoreLayout.LongPage;
        public StructuredScoreRenderStyle PresentationStyle => StructuredScoreRenderStyle.ForLayout(DisplayStyle,PresentationLayout);
        public void SetPresentationLayout(StructuredScoreLayout layout) => PresentationLayout=layout;
        public bool IsFolderScoped => !string.IsNullOrWhiteSpace(scorePath);
        public string Error { get; private set; }
        public bool IsValid => Error==null;
        public bool IsDirty => JsonSerializer.Serialize(original)!=JsonSerializer.Serialize(draft);
        public event Action Changed;
        public event Action ValidationChanged;
        public StructuredScoreRenderConfigViewModel(StructuredScoreRenderStyle value, string scorePath = null)
        {
            this.scorePath = scorePath;
            // 从当前实际样式开始编辑；未设置文件夹配置时保留单曲已有字体和间距。
            original = StructuredScoreRenderStyle.ForCurrentEngine(value)
                ?? Core.ConfigManager.Instance.GetStructuredScoreFolderRenderStyle(scorePath);
            draft = original.Clone();
        }
        public bool Edit(Action<StructuredScoreRenderSnapshot> update,string field="general")
        {
            if(!CanEditLayout)return false;
            try { var next=DisplayStyle;update(next.Snapshot);next.Validate();draft=next;errors.Remove(field);Error=errors.Count==0?null:string.Join("\n",errors.Values);ValidationChanged?.Invoke();if(IsValid)Changed?.Invoke();return true; }
            catch(ScoreIntegrationException ex){SetError(ex.Message,field);return false;}
        }
        public void Select(StructuredScoreRenderStyle style)
        {style?.Validate();draft=StructuredScoreRenderStyle.ForCurrentEngine(style);errors.Clear();Error=null;ValidationChanged?.Invoke();Changed?.Invoke();}
        public void SelectPreset(StructuredScoreRenderStyle style)
        {
            if(!CanEditLayout)return; // 显示层固定标准版不应成为持久化选择。
            // 已有文件夹立即持久化；尚无保存位置的歌谱只修改当前草稿。
            style.Validate();
            if (IsFolderScoped) Core.ConfigManager.Instance.SetStructuredScoreFolderRenderStyle(scorePath, style);
            Select(style);
        }
        public void RestorePreset()=>Select(StructuredScoreRenderStyle.CreatePreset(StructuredScoreRenderStyle.Presets.Any(p=>p.Id==DisplayStyle.BasePresetId)?DisplayStyle.BasePresetId:StructuredScoreRenderStyle.DefaultPresetId));
        public void ReloadFolder()=>Select(Core.ConfigManager.Instance.GetStructuredScoreFolderRenderStyle(scorePath));
        public void SaveFolder()
        {
            if (!IsValid) throw new ScoreIntegrationException(Error);
            if (IsFolderScoped) Core.ConfigManager.Instance.SetStructuredScoreFolderRenderStyle(scorePath, DisplayStyle);
        }
        public void SetError(string error,string field="general"){errors[field]=error;Error=string.Join("\n",errors.Values);ValidationChanged?.Invoke();}
    }
}
