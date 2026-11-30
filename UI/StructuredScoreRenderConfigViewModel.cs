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
        private StructuredScoreRenderStyle draft;
        private readonly Dictionary<string,string> errors=new();
        public StructuredScoreRenderStyle Draft => draft?.Clone();
        public StructuredScoreRenderStyle DisplayStyle => StructuredScoreRenderStyle.ForCurrentEngine(Draft ?? Core.ConfigManager.Instance.DefaultScoreRenderStyle) ?? StructuredScoreRenderStyle.CreatePreset("standard-4x3-v1");
        public string Error { get; private set; }
        public bool IsValid => Error==null;
        public bool IsDirty => JsonSerializer.Serialize(original)!=JsonSerializer.Serialize(draft);
        public bool IsLegacy => draft==null && Core.ConfigManager.Instance.DefaultScoreRenderStyle==null;
        public event Action Changed;
        public event Action ValidationChanged;
        public StructuredScoreRenderConfigViewModel(StructuredScoreRenderStyle value){original=StructuredScoreRenderStyle.ForCurrentEngine(Core.ConfigManager.Instance.DefaultScoreRenderStyle ?? value);draft=original?.Clone();}
        public bool Edit(Action<StructuredScoreRenderSnapshot> update,string field="general")
        {
            try { var next=DisplayStyle;update(next.Snapshot);next.Validate();draft=next;errors.Remove(field);Error=errors.Count==0?null:string.Join("\n",errors.Values);ValidationChanged?.Invoke();if(IsValid)Changed?.Invoke();return true; }
            catch(ScoreIntegrationException ex){SetError(ex.Message,field);return false;}
        }
        public void Select(StructuredScoreRenderStyle style)
        {style?.Validate();draft=StructuredScoreRenderStyle.ForCurrentEngine(style);errors.Clear();Error=null;ValidationChanged?.Invoke();Changed?.Invoke();}
        public void SelectPreset(StructuredScoreRenderStyle style)
        {
            // 方案选择立即全局持久化；下一首的旧快照不能覆盖当前选择。
            style.Validate();Core.ConfigManager.Instance.DefaultScoreRenderStyle=style;Select(style);
        }
        public void RestorePreset()=>Select(StructuredScoreRenderStyle.CreatePreset(StructuredScoreRenderStyle.Presets.Any(p=>p.Id==DisplayStyle.BasePresetId)?DisplayStyle.BasePresetId:"standard-4x3-v1"));
        public void ClearSong()=>Select(Core.ConfigManager.Instance.DefaultScoreRenderStyle);
        public void SaveGlobal()=>Core.ConfigManager.Instance.DefaultScoreRenderStyle=DisplayStyle;
        public void SetError(string error,string field="general"){errors[field]=error;Error=string.Join("\n",errors.Values);ValidationChanged?.Invoke();}
    }
}
