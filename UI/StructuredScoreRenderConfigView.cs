using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ImageColorChanger.Services.OnlineScores;
using UserControl=System.Windows.Controls.UserControl;
using ComboBox=System.Windows.Controls.ComboBox;
using TextBox=System.Windows.Controls.TextBox;
using Button=System.Windows.Controls.Button;
using Orientation=System.Windows.Controls.Orientation;
using HorizontalAlignment=System.Windows.HorizontalAlignment;
using Brushes=System.Windows.Media.Brushes;
using Panel=System.Windows.Controls.Panel;
using Brush=System.Windows.Media.Brush;

namespace ImageColorChanger.UI
{
    /// <summary>紧凑的独立配置区；颜色和和弦复用编辑器原控件，背景不在此处配置。</summary>
    public sealed class StructuredScoreRenderConfigView:UserControl
    {
        private readonly StructuredScoreRenderConfigViewModel model;
        private readonly FrameworkElement color,chords;
        private readonly StackPanel fields=new();
        private readonly StackPanel common=new();
        private readonly TextBlock error=new(){Foreground=Brushes.Firebrick,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,0)};
        private bool loading;
        private ComboBox preset;
        private TextBlock dimensions;
        private string selectedPresetId;
        public event Action CloseRequested;
        public StructuredScoreRenderConfigView(StructuredScoreRenderConfigViewModel model,FrameworkElement color,FrameworkElement chords)
        {
            this.model=model;this.color=color;this.chords=chords;MinWidth=270;
            Background=Brushes.White;Foreground=(Brush)new BrushConverter().ConvertFromString("#334155");
            var root=new DockPanel{Margin=new Thickness(14,10,14,10)};Content=root;
            var heading=new DockPanel{Margin=new Thickness(0,0,0,12)};
            var close=new Button{Content=new MaterialDesignThemes.Wpf.PackIcon{Kind=MaterialDesignThemes.Wpf.PackIconKind.ChevronRight},ToolTip="收起谱面配置",Width=30,Height=30,Padding=new Thickness(4)};
            close.Click+=(_,_)=>CloseRequested?.Invoke();DockPanel.SetDock(close,Dock.Right);heading.Children.Add(close);
            close.SetResourceReference(StyleProperty,"ScoreEditorButton");
            heading.Children.Add(new TextBlock{Text="谱面配置",FontSize=16,FontWeight=FontWeights.SemiBold,VerticalAlignment=VerticalAlignment.Center});
            DockPanel.SetDock(heading,Dock.Top);root.Children.Add(heading);
            DockPanel.SetDock(common,Dock.Top);root.Children.Add(common);
            DockPanel.SetDock(error,Dock.Bottom);root.Children.Add(error);
            root.Children.Add(new ScrollViewer{Content=fields,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled});
            model.ValidationChanged+=()=>{error.Foreground=model.IsValid?Brushes.SlateGray:Brushes.Firebrick;error.Text=model.Error ?? LayoutHint;};
            model.Changed+=()=>{if(dimensions!=null){var s=model.PresentationStyle.Snapshot;dimensions.Text=model.CanEditLayout?$"{s.PageWidth} × {s.PageHeight} px · 上限 {s.MaximumBandsPerPage} 行"+(model.IsDirty?" · 已调整":""):$"{s.PageWidth} px 宽 · 长页固定标准版";}};
            Rebuild();
        }
        private void Label(string text)=>fields.Children.Add(new TextBlock{Text=text,FontWeight=FontWeights.Medium,Margin=new Thickness(0,10,0,5)});
        private string ScopeHint => model.IsFolderScoped
            ? "方案选择立即生效；字体、字号和间距点击保存后应用到当前文件夹内的全部码谱。"
            : "当前歌谱配置草稿。";
        private string LayoutHint => model.CanEditLayout?ScopeHint:StructuredScorePresetMenu.LongPageHint;
        private sealed record PresetChoice(string Name,string Id){public override string ToString()=>Name;}
        private sealed record Option(string Name,string Value){public override string ToString()=>Name;}
        public void SetLayout(StructuredScoreLayout layout)
        {if(model.PresentationLayout==layout)return;model.SetPresentationLayout(layout);Rebuild();}
        public void Rebuild()
        {
            loading=true;
            // 移除复用控件的旧父容器后再重建，避免WPF多父节点。
            if(color.Parent is Panel cp)cp.Children.Remove(color);
            if(chords.Parent is Panel hp)hp.Children.Remove(chords);
            fields.Children.Clear();common.Children.Clear();var style=model.PresentationStyle;
            common.Children.Add(new TextBlock{Text=model.IsFolderScoped?"排版方案（当前文件夹）":"排版方案（当前歌谱）",FontWeight=FontWeights.Medium,Margin=new Thickness(0,0,0,5)});preset=new ComboBox{MinHeight=34,MaxDropDownHeight=300,Foreground=Foreground};
            foreach(var p in StructuredScoreRenderStyle.Presets)preset.Items.Add(new PresetChoice(p.Name,p.Id));
            string displayed=model.CanEditLayout?selectedPresetId??style.BasePresetId:style.BasePresetId;
            preset.SelectedItem=preset.Items.Cast<PresetChoice>().FirstOrDefault(c=>c.Id==displayed);common.Children.Add(preset);
            preset.IsEnabled=model.CanEditLayout;
            if(!model.CanEditLayout){preset.ToolTip=StructuredScorePresetMenu.LongPageHint;ToolTipService.SetShowOnDisabled(preset,true);}
            preset.SelectionChanged+=(_,_)=>{if(loading||!model.CanEditLayout)return;var c=(PresetChoice)preset.SelectedItem;if(c==null)return;try{model.SelectPreset(StructuredScoreRenderStyle.CreatePreset(c.Id));selectedPresetId=c.Id;Rebuild();}catch(Exception ex){model.SetError("选择未保存："+ex.Message);}};
            dimensions=new TextBlock{Text=model.CanEditLayout?$"{style.Snapshot.PageWidth} × {style.Snapshot.PageHeight} px · 上限 {style.Snapshot.MaximumBandsPerPage} 行"+(model.IsDirty?" · 已调整":""):$"{style.Snapshot.PageWidth} px 宽 · 长页固定标准版",FontSize=12,Foreground=Brushes.SlateGray,Margin=new Thickness(0,5,0,4)};common.Children.Add(dimensions);
            chords.Margin=new Thickness(0,6,0,10);common.Children.Add(chords);
            if(style.BasePresetId=="adaptive-4x3-v1") common.Children.Add(new TextBlock{Text="全曲统一字号，联合选择弹性间距、完整小节断行与分页。切换方案会重新规划自动布局；旧人工方案另存保留，Portable仍冻结。",FontSize=12,TextWrapping=TextWrapping.Wrap,Foreground=Brushes.SlateGray,Margin=new Thickness(0,4,0,4)});
            Label("谱面配色");color.Width=double.NaN;color.Margin=new Thickness(0,0,0,6);fields.Children.Add(color);
            Label("字体与字号（输出 px）");
            Font("标题字体",s=>s.FontRoles.Title,(s,r)=>s.FontRoles.Title=r);
            Number(fields,"标题大小",43.2,155.52,s=>s.TitleSizePx,(s,v)=>s.TitleSizePx=v);
            Font("歌词字体",s=>s.FontRoles.Lyrics,(s,r)=>s.FontRoles.Lyrics=r);
            Number(fields,style.BasePresetId=="adaptive-4x3-v1"?"正文搜索上限（42.24～58）":"歌词大小",style.BasePresetId=="adaptive-4x3-v1"?42.24:31.68,style.BasePresetId=="adaptive-4x3-v1"?58:114.048,s=>s.LyricSizePx,(s,v)=>{s.LyricSizePx=v;if(style.BasePresetId=="adaptive-4x3-v1")s.NoteSizePx=v;s.LyricLineGapPx=Math.Max(s.LyricLineGapPx,v);});
            Font("简谱数字",s=>s.FontRoles.Notes,(s,r)=>s.FontRoles.Notes=r);
            if(style.BasePresetId!="adaptive-4x3-v1")Number(fields,"数字大小",31.68,114.048,s=>s.NoteSizePx,(s,v)=>{s.NoteSizePx=v;s.NoteLyricGapPx=Math.Max(s.NoteLyricGapPx,v);});
            var advanced=new StackPanel();
            var alignOptions=new[]{new Option("居中","Center"),new Option("左对齐","Left"),new Option("右对齐","Right")};
            var align=new ComboBox{ItemsSource=alignOptions,SelectedItem=alignOptions.First(o=>o.Value==style.Snapshot.TitleAlignment),ToolTip="标题对齐",MinHeight=30,Foreground=Foreground};advanced.Children.Add(new TextBlock{Text="标题对齐",FontSize=12});advanced.Children.Add(align);align.SelectionChanged+=(_,_)=>{if(!loading)model.Edit(s=>s.TitleAlignment=((Option)align.SelectedItem).Value,"标题对齐");};
            Number(advanced,"页头字号",28.8,103.68,s=>s.HeaderTextSizePx,(s,v)=>s.HeaderTextSizePx=v);
            Number(advanced,"左边距",0,384,s=>s.MarginLeftPx,(s,v)=>s.MarginLeftPx=v);
            Number(advanced,"右边距",0,384,s=>s.MarginRightPx,(s,v)=>s.MarginRightPx=v);
            Number(advanced,"上边距",0,216,s=>s.MarginTopPx,(s,v)=>s.MarginTopPx=v);
            Number(advanced,"下边距",0,216,s=>s.MarginBottomPx,(s,v)=>s.MarginBottomPx=v);
            Number(advanced,"页头间距",0,200,s=>s.HeaderGapPx,(s,v)=>s.HeaderGapPx=v);
            Number(advanced,"谱行间距",0,200,s=>s.BandGapPx,(s,v)=>s.BandGapPx=v);
            if(style.Snapshot.UniformNoteSpacing)
                Number(advanced,"音符列间隙",0,50,s=>s.NoteColumnGapPx??(s.PageWidth/1920f*8),(s,v)=>s.NoteColumnGapPx=v);
            Number(advanced,"歌词行距",31.68,220,s=>s.LyricLineGapPx,(s,v)=>s.LyricLineGapPx=v);
            Number(advanced,"音符到歌词",31.68,240,s=>s.NoteLyricGapPx,(s,v)=>s.NoteLyricGapPx=v);
            Number(advanced,"每页最多行数",1,style.BasePresetId=="adaptive-4x3-v1"?12:style.BasePresetId=="medium-print-4x3-v1"?8:5,s=>s.MaximumBandsPerPage,(s,v)=>s.MaximumBandsPerPage=(int)Math.Round(v),true);
            fields.Children.Add(MakeExpander("间距与页头",advanced));
            fields.Children.Add(new TextBlock{Text="八度点、线条与连线跟随简谱字号；源谱 Off:hx 仍隐藏和弦。",FontSize=12,TextWrapping=TextWrapping.Wrap,Foreground=Brushes.SlateGray,Margin=new Thickness(0,12,0,0)});
            var actions=new WrapPanel{Margin=new Thickness(0,10,0,0)};
            AddAction(actions,"恢复方案",()=>{model.RestorePreset();selectedPresetId=model.DisplayStyle.BasePresetId;Rebuild();});AddAction(actions,"恢复文件夹配置",()=>{model.ReloadFolder();selectedPresetId=model.DisplayStyle.BasePresetId;Rebuild();});fields.Children.Add(actions);
            // 内置智能版、标准版和大字版；旧中字版只读兼容；保留旧自定义存储，不新增或删除用户方案。
            foreach(FrameworkElement child in fields.Children)
                if(child!=color && child is not TextBlock)child.IsEnabled=model.CanEditLayout;
            loading=false;error.Foreground=model.IsValid?Brushes.SlateGray:Brushes.Firebrick;
            error.Text=model.Error??LayoutHint;
        }
        private Expander MakeExpander(string heading,object content)
        {
            var expander=new Expander{Header=heading,Content=content,Margin=new Thickness(0,12,0,0),Background=Brushes.Transparent,Foreground=Foreground};
            expander.SetResourceReference(StyleProperty,"ScoreEditorExpander");return expander;
        }
        private void AddAction(Panel parent,string name,Action action)
        {var b=new Button{Content=name,FontSize=12,Padding=new Thickness(8,5,8,5),Margin=new Thickness(0,4,6,0),MinHeight=30};b.SetResourceReference(StyleProperty,"ScoreEditorButton");b.Click+=(_,_)=>{try{action();}catch(Exception e){model.SetError("配置未保存："+e.Message);}};parent.Children.Add(b);}
        private void Font(string label,Func<StructuredScoreRenderSnapshot,StructuredScoreFontRole> read,Action<StructuredScoreRenderSnapshot,StructuredScoreFontRole> write)
        {
            fields.Children.Add(new TextBlock{Text=label,FontSize=12,Margin=new Thickness(0,6,0,4)});
            var choices=StructuredScoreRenderFontResolver.Choices();var role=read(model.PresentationStyle.Snapshot);
            var fontRow=new Grid();fontRow.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});fontRow.ColumnDefinitions.Add(new(){Width=new GridLength(78)});fields.Children.Add(fontRow);
            var combo=new ComboBox{ItemsSource=choices,MinHeight=30,MaxDropDownHeight=240,ToolTip=role.Family+" · "+role.File,Foreground=Foreground};combo.SelectedItem=choices.FirstOrDefault(c=>c.Role.Family==role.Family&&c.Role.File==role.File&&c.Role.Weight==role.Weight)??choices.FirstOrDefault(c=>c.Role.Family==role.Family);fontRow.Children.Add(combo);
            combo.SelectionChanged+=(_,_)=>{if(!loading&&combo.SelectedItem is StructuredScoreRenderFontResolver.FontChoice c)model.Edit(s=>write(s,new(){Source=c.Role.Source,File=c.Role.File,Family=c.Role.Family,Weight=c.Role.Weight,FaceIndex=c.Role.FaceIndex}),label);};
            var weightOptions=new[]{new Option("常规","Regular"),new Option("半粗","SemiBold"),new Option("粗体","Bold"),new Option("细体","Light")};
            var weight=new ComboBox{ItemsSource=weightOptions,SelectedItem=weightOptions.First(o=>o.Value==role.Weight),MinHeight=30,FontSize=12,Margin=new Thickness(6,0,0,0),ToolTip="系统字体选择真实字重；目录字体选择对应登记文件",Foreground=Foreground};Grid.SetColumn(weight,1);fontRow.Children.Add(weight);
            var fontInfo=new TextBlock{FontSize=11,Foreground=Brushes.SlateGray,TextWrapping=TextWrapping.Wrap};fields.Children.Add(fontInfo);bool syncing=false;
            void ShowActual(){using var lease=StructuredScoreRenderFontResolver.Acquire(read(model.DisplayStyle.Snapshot));fontInfo.Text=lease.Notice??"";fontInfo.Visibility=lease.Notice==null?Visibility.Collapsed:Visibility.Visible;}
            ShowActual();
            combo.SelectionChanged+=(_,_)=>{if(loading||combo.SelectedItem is not StructuredScoreRenderFontResolver.FontChoice c)return;syncing=true;weight.SelectedItem=weightOptions.First(o=>o.Value==c.Role.Weight);syncing=false;ShowActual();};
            weight.SelectionChanged+=(_,_)=>{if(loading||syncing||weight.SelectedItem is not Option selected)return;var current=read(model.DisplayStyle.Snapshot);var w=selected.Value;var exact=choices.FirstOrDefault(c=>c.Role.Family==current.Family&&c.Role.Weight==w);if(current.Source=="catalog"&&exact==null){model.SetError("该字体没有登记此字重文件，请选择已有字重。",label+"字重");return;}model.Edit(s=>write(s,current.Source=="catalog"?exact.Role:new(){Family=current.Family,Weight=w}),label+"字重");ShowActual();};
        }
        private void Number(Panel parent,string label,double min,double max,Func<StructuredScoreRenderSnapshot,float> read,Action<StructuredScoreRenderSnapshot,float> write,bool integer=false)
        {
            if(!integer)
            {
                float unit=model.DisplayStyle.Snapshot.PageWidth/1920f;min*=unit;max*=unit;
                if(label is "左边距" or "右边距")max=model.DisplayStyle.Snapshot.PageWidth*.2;
                if(label is "上边距" or "下边距")max=model.DisplayStyle.Snapshot.PageHeight*.2;
            }
            var row=new Grid{Margin=new Thickness(0,7,0,2)};row.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});row.ColumnDefinitions.Add(new(){Width=new GridLength(67)});
            row.Children.Add(new TextBlock{Text=label,FontSize=12,VerticalAlignment=VerticalAlignment.Center});
            var box=new TextBox{Text=read(model.PresentationStyle.Snapshot).ToString("0.##",CultureInfo.InvariantCulture),MinHeight=27,Padding=new Thickness(5,2,5,2),VerticalContentAlignment=VerticalAlignment.Center,ToolTip=$"{min:0.##}～{max:0.##}"};Grid.SetColumn(box,1);row.Children.Add(box);parent.Children.Add(row);
            var slider=new Slider{Minimum=min,Maximum=max,Value=read(model.PresentationStyle.Snapshot),TickFrequency=integer?1:1,IsSnapToTickEnabled=integer,Margin=new Thickness(0,0,0,2)};parent.Children.Add(slider);bool local=false;
            System.Windows.Automation.AutomationProperties.SetName(box,label+"输入");System.Windows.Automation.AutomationProperties.SetName(slider,label);
            slider.ValueChanged+=(_,_)=>{if(local||loading)return;local=true;box.Text=slider.Value.ToString(integer?"0":"0.##",CultureInfo.InvariantCulture);local=false;model.Edit(s=>write(s,(float)slider.Value),label);};
            box.TextChanged+=(_,_)=>{if(local||loading)return;if(!float.TryParse(box.Text,NumberStyles.Float,CultureInfo.InvariantCulture,out var v)||!float.IsFinite(v)||v<min||v>max||integer&&v!=Math.Round(v)){model.SetError($"{label}须为{min:0.##}～{max:0.##}"+(integer?"的整数。":" px。"),label);return;}if(model.Edit(s=>write(s,v),label)){local=true;slider.Value=v;local=false;}};
        }
    }
}
