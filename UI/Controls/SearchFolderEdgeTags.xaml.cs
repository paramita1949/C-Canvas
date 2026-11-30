using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using UserControl = System.Windows.Controls.UserControl;
using Path = System.Windows.Shapes.Path;

namespace ImageColorChanger.UI.Controls
{
    /// <summary>本地数字搜索分类的纵向贴边卡片；不执行查询或打开文件。</summary>
    public partial class SearchFolderEdgeTags : UserControl
    {
        public event Action<int?> FolderSelected;
        public int? SelectedFolderId { get; private set; }
        public int CardCount => Cards.Children.Count + (AllFolderHeader.Content == null ? 0 : 1);
        public bool IsCollapsed { get; private set; }

        public SearchFolderEdgeTags()
        {
            InitializeComponent();
            SizeChanged += (_, _) => UpdateOverflowActions();
        }

        public void ClearCards()
        {
            Cards.Children.Clear();
            AllFolderHeader.Content = null;
            SelectedFolderId = null;
            CardsScroll.ScrollToTop();
            OverflowActions.Visibility = Visibility.Collapsed;
        }

        public void AddFolder(int? id, string label, int count, string tooltip)
        {
            var content = new Grid();
            content.ColumnDefinitions.Add(new ColumnDefinition());
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var name = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis, MaxHeight = 40,
                VerticalAlignment = VerticalAlignment.Center };
            var quantity = new Border { CornerRadius = new CornerRadius(10),
                Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(7, 2, 7, 2),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = count.ToString(), FontSize = 12 } };
            quantity.SetResourceReference(Border.BackgroundProperty, "BrushMenuSubSurface");
            Grid.SetColumn(quantity, 1);
            content.Children.Add(name); content.Children.Add(quantity);
            var card = new ToggleButton { Tag = id, Content = content, ToolTip = tooltip,
                Style = (Style)FindResource("FolderEdgeCard") };
            card.MouseEnter += (_, _) => AnimateCard(card, 3);
            card.MouseLeave += (_, _) => AnimateCard(card, 0);
            // 选中胶囊显示勾选符号，不只依靠颜色；取消选中后不占标签宽度。
            var selectedMark = new Path { Data = Geometry.Parse("M1 5L4 8L10 1"), Width = 10, Height = 8,
                Stretch = Stretch.Fill, StrokeThickness = 1.8, Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
            selectedMark.SetResourceReference(Path.StrokeProperty, "BrushBrandPrimary");
            var caption = new DockPanel();
            content.Children.Remove(name);
            caption.Children.Add(selectedMark); caption.Children.Add(name);
            content.Children.Insert(0, caption);
            card.Checked += (_, _) => selectedMark.Visibility = Visibility.Visible;
            card.Unchecked += (_, _) => selectedMark.Visibility = Visibility.Collapsed;
            System.Windows.Automation.AutomationProperties.SetName(card, $"{label}，{count}项");
            card.Click += (_, _) =>
            {
                SelectFolder(id);
                card.BringIntoView();
                FolderSelected?.Invoke(id);
            };
            if (id.HasValue) Cards.Children.Add(card);
            else
            {
                // 展开时“全部”和折叠入口相邻；收起时与分类一起隐藏。
                card.Padding = new Thickness(10, 6, 10, 6);
                card.Margin = new Thickness(4, 0, 4, 8);
                card.MinHeight = 34;
                AllFolderHeader.Content = card;
            }
            card.IsChecked = Equals(id, SelectedFolderId);
        }

        public void SelectFolder(int? id)
        {
            SelectedFolderId = id;
            foreach (var card in Cards.Children.OfType<ToggleButton>())
                card.IsChecked = Equals(card.Tag, id);
            if (AllFolderHeader.Content is ToggleButton all) all.IsChecked = !id.HasValue;
        }

        public void SetCollapsed(bool collapsed)
        {
            IsCollapsed = collapsed;
            TagsHeader.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
            ExpandTagsButton.Visibility = collapsed ? Visibility.Visible : Visibility.Collapsed;
            // 主界面设置的最小宽度不能在收起时留下空白热区。
            if (collapsed) SetCurrentValue(MinWidthProperty, 0d);
            CardsScroll.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
            Cards.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
            CollapseTagsIcon.Data = Geometry.Parse(collapsed ? "M4 2 L10 8 L4 14" : "M10 2 L4 8 L10 14");
            CollapseTagsButton.ToolTip = "收起全部搜索标签，保留搜索结果";
            System.Windows.Automation.AutomationProperties.SetName(CollapseTagsButton, collapsed ? "展开" : "折叠");
            UpdateOverflowActions();
        }

        private void CollapseTagsButton_Click(object sender, RoutedEventArgs e) => SetCollapsed(!IsCollapsed);

        private static void AnimateCard(ToggleButton card, double offset)
        {
            card.ApplyTemplate();
            if (card.Template.FindName("CardMotion", card) is not TranslateTransform transform) return;
            if (!SystemParameters.ClientAreaAnimation)
            {
                transform.BeginAnimation(TranslateTransform.XProperty, null);
                transform.X = 0;
                return;
            }
            transform.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(offset,
                TimeSpan.FromMilliseconds(160)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        }

        private void CardsScroll_ScrollChanged(object sender, ScrollChangedEventArgs e) => UpdateOverflowActions();

        private void UpdateOverflowActions()
        {
            if (CardsScroll == null || OverflowActions == null) return;
            // 按完整分类高度判定，避免溢出按钮占高后导致其自身来回显隐。
            bool overflow = !IsCollapsed && Cards.DesiredSize.Height + TagsHeader.ActualHeight > MaxHeight + .5;
            OverflowActions.Visibility = overflow ? Visibility.Visible : Visibility.Collapsed;
            PreviousCards.IsEnabled = CardsScroll.VerticalOffset > .5;
            NextCards.IsEnabled = CardsScroll.VerticalOffset < CardsScroll.ScrollableHeight - .5;
        }

        private void PreviousCards_Click(object sender, RoutedEventArgs e) =>
            CardsScroll.ScrollToVerticalOffset(CardsScroll.VerticalOffset - Math.Max(46, CardsScroll.ViewportHeight * .75));

        private void NextCards_Click(object sender, RoutedEventArgs e) =>
            CardsScroll.ScrollToVerticalOffset(CardsScroll.VerticalOffset + Math.Max(46, CardsScroll.ViewportHeight * .75));
    }
}
