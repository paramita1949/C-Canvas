using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Windows;
using ImageColorChanger.UI.Controls;
using Button = System.Windows.Controls.Button;

namespace ImageColorChanger.UI
{
    public partial class NoticeCenterWindow : Window
    {
        public sealed class MessageEntry
        {
            public string Key { get; set; }
            public string Title { get; set; }
            public string Summary { get; set; }
            public bool IsRead { get; set; }
            public bool IsUrgent { get; set; }
            public string AccessibleName => Title + (IsUrgent ? "，紧急消息" : "") + (IsRead ? "，已读" : "，未读");
        }
        private string _fingerprint;
        public event Action<string> MessageRequested;
        public NoticeCenterWindow()
        {
            InitializeComponent();
            PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) { e.Handled = true; Close(); } };
            Loaded += (_, _) =>
            {
                MaxWidth = Math.Max(MinWidth, SystemParameters.WorkArea.Width - 40);
                MaxHeight = Math.Max(MinHeight, SystemParameters.WorkArea.Height - 40);
                Width = Math.Min(Width, MaxWidth); Height = Math.Min(Height, MaxHeight);
            };
        }
        public void UpdateMessages(IEnumerable<UserCenterNotice> notices)
        {
            var rows = (notices ?? Array.Empty<UserCenterNotice>()).Where(n => n != null).Select(n => new MessageEntry
            { Key = n.Key, Title = n.Title, Summary = n.Summary, IsRead = n.IsRead, IsUrgent = n.IsUrgent }).ToList();
            var fingerprint = JsonSerializer.Serialize(rows);
            if (_fingerprint == fingerprint) return;
            _fingerprint = fingerprint;
            Messages.ItemsSource = rows;
            var unread = rows.Count(n => !n.IsRead);
            UnreadText.Text = rows.Count == 0 ? string.Empty : unread > 0 ? $"{unread} 条未读" : "全部已读";
            EmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        private void MessageButton_Click(object sender, RoutedEventArgs e)
        { if (sender is Button { Tag: string key }) MessageRequested?.Invoke(key); }
        private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
    }
}
