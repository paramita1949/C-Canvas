using System;
using System.Collections.Generic;
using System.Windows.Controls;
using ImageColorChanger.Services.OnlineScores;

namespace ImageColorChanger.UI
{
    /// <summary>排版选项显示实际有效方案；固定长页不修改原文件夹方案。</summary>
    internal static class StructuredScorePresetMenu
    {
        internal const string LongPageHint = "长页固定使用标准版；切回分页或合页后恢复原方案。";
        internal static IEnumerable<MenuItem> Create(StructuredScoreLayout layout, StructuredScoreRenderStyle saved, Action<string> select)
        {
            bool fixedStyle=layout==StructuredScoreLayout.LongPage;
            string selected=StructuredScoreRenderStyle.ForLayout(saved,layout)?.BasePresetId;
            foreach(var preset in StructuredScoreRenderStyle.Presets)
            {
                var item=new MenuItem{Header=preset.Name,Tag=preset.Id,IsCheckable=true,
                    IsChecked=selected==preset.Id,IsEnabled=!fixedStyle};
                if(fixedStyle){item.ToolTip=LongPageHint;ToolTipService.SetShowOnDisabled(item,true);}
                item.Click+=(_,_)=>{if(!fixedStyle)select?.Invoke(preset.Id);};
                yield return item;
            }
        }
    }
}
