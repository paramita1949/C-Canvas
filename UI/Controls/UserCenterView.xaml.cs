using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using ImageColorChanger.Services;
using Button = System.Windows.Controls.Button;
using UserControl = System.Windows.Controls.UserControl;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Rectangle = System.Windows.Shapes.Rectangle;
using Point = System.Windows.Point;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using Path = System.Windows.Shapes.Path;

namespace ImageColorChanger.UI.Controls
{
 public sealed class UserCenterSnapshot
 {
  public bool IsAuthenticated { get; set; }
  public bool HasValidSession { get; set; }
  public bool? AlipayBound { get; set; }
  public bool AlipayRefreshing { get; set; }
  public string AlipayQueryError { get; set; }
  public bool? PasswordConfigured { get; set; }
  public string Username { get; set; }
  public string Version { get; set; }
  public string ThemeName { get; set; }
  public string ThemeHex { get; set; } = "#917878";
  public int RemainingDays { get; set; }
  public string LicenseType { get; set; }
  public bool? IsVip { get; set; }
  public int? RegistrationTrialDays { get; set; }
  public DateTime? ExpiresAt { get; set; }
  public int ResetCount { get; set; }
  public string DeviceSummary { get; set; }
  public string HardwareId { get; set; }
  public bool Refreshing { get; set; }
  public string Status { get; set; }
  public IReadOnlyList<UserCenterNotice> Notices { get; set; } = Array.Empty<UserCenterNotice>();
  public IReadOnlyList<UserCenterTheme> Themes { get; set; } = Array.Empty<UserCenterTheme>();
  public int UnreadCount => (Notices ?? Array.Empty<UserCenterNotice>()).Count(n => !n.IsRead);
 }
 public sealed class UserCenterNotice
 {
  public string Key { get; set; }
  public string Title { get; set; }
  public string Summary { get; set; }
  public string ImageUrl { get; set; }
  public bool IsRead { get; set; }
  public bool IsUrgent { get; set; }
 }
 public sealed class UserCenterTheme { public string Name { get; set; } public string Hex { get; set; } }
 public sealed class UserCenterActionEventArgs : EventArgs
 {
  public string Action { get; set; }
  public string Value { get; set; }
 }
 public partial class UserCenterView : UserControl
 {
  private UserCenterSnapshot _snapshot = new();
  private string _page = "account";
  private Button _opener;
  private string _snapshotFingerprint;
  internal const string AuthorEmail = "before@yongmu.com.cn";
  private System.Windows.Media.Imaging.BitmapSource _authorWechat;
  private string AvatarInitial => _snapshot.IsAuthenticated && !string.IsNullOrWhiteSpace(_snapshot.Username)
   ? System.Globalization.StringInfo.GetNextTextElement(_snapshot.Username) : "用户";
  public bool IsPanelOpen => UserPopup.IsOpen;
  public event EventHandler<UserCenterActionEventArgs> ActionRequested;
  public UserCenterView()
  {
   InitializeComponent();
   UserPopup.PlacementTarget = this;
   UserPopup.CustomPopupPlacementCallback = (popup,target,offset) => new[] {
    new CustomPopupPlacement(new Point(target.Width-popup.Width+14,target.Height-4),PopupPrimaryAxis.Horizontal) };
   Unloaded += (_,_) => ClosePanel(false);
  }
  public void UpdateSnapshot(UserCenterSnapshot snapshot)
  {
   var fingerprint = System.Text.Json.JsonSerializer.Serialize(snapshot ?? new());
   if (fingerprint == _snapshotFingerprint) return;
   _snapshotFingerprint = fingerprint;
   var previous = _snapshot;
   _snapshot = snapshot ?? new();
   AvatarText.Text = AvatarInitial;
   AvatarText.FontSize = _snapshot.IsAuthenticated && !string.IsNullOrWhiteSpace(_snapshot.Username) ? 20 : 16;
   AvatarUnreadDot.Visibility = _snapshot.UnreadCount > 0 ? Visibility.Visible : Visibility.Collapsed;
   System.Windows.Automation.AutomationProperties.SetName(AccountButton,
    _snapshot.UnreadCount > 0 ? $"账号菜单，{_snapshot.UnreadCount} 条未读消息" : "账号菜单");
   if (previous.IsAuthenticated != _snapshot.IsAuthenticated || previous.Username != _snapshot.Username) ClosePanel(false);
   if (UserPopup.IsOpen)
   {
    var focus = Keyboard.FocusedElement as FrameworkElement;
    var key = focus?.Tag as string;
    RenderPage();
    if (key != null) MenuBody.Dispatcher.BeginInvoke(new Action(()=>MenuBody.Children.OfType<Border>().SelectMany(b => DescendantButtons(b)).FirstOrDefault(b => Equals(b.Tag,key))?.Focus()));
   }
  }
  private static IEnumerable<Button> DescendantButtons(DependencyObject root)
  {
   if (root is Button button) yield return button;
   for(var i=0;i<VisualTreeHelper.GetChildrenCount(root);i++) foreach(var item in DescendantButtons(VisualTreeHelper.GetChild(root,i))) yield return item;
  }
  public void OpenAccount()
  {
   Open("account",AccountButton);
   if(UserPopup.IsOpen && _snapshot.IsAuthenticated && !_snapshot.AlipayBound.HasValue)
    Request("load_third_party",null,false);
  }
  public void ClosePanel(bool restoreFocus = true) { UserPopup.IsOpen = false; if (restoreFocus) _opener?.Focus(); }
  private void Open(string page, Button opener)
  {
   if (UserPopup.IsOpen && _page == page && _opener == opener) { ClosePanel(); return; }
   _opener = opener; _page=page; RenderPage(); UserPopup.IsOpen=true;
  }
  private void Navigate(string page)
  {
   _page=page; RenderPage(); FocusFirst();
   if (page == "devices") Request("load_devices",null,false);
   if (page == "third_party") Request("load_third_party",null,false);
  }
  private void Request(string action,string value=null,bool close=true)
  {
   if(close) ClosePanel();
   ActionRequested?.Invoke(this,new UserCenterActionEventArgs {Action=action,Value=value});
  }
  private void AccountButton_Click(object sender,RoutedEventArgs e) => OpenAccount();
  private void UserPopup_Opened(object sender,EventArgs e) => FocusFirst();
  private void UserPopup_Closed(object sender,EventArgs e) { _page="account"; }
  private void FocusFirst() => Dispatcher.BeginInvoke(new Action(()=>MenuBody.MoveFocus(new TraversalRequest(FocusNavigationDirection.First))));
  private void PopupSurface_PreviewKeyDown(object sender,KeyEventArgs e)
  {
   if(e.Key==Key.Escape) {ClosePanel();e.Handled=true;}
   else if(e.Key==Key.Left && _page is "appearance" or "devices" or "third_party" or "about_author") {Navigate("account");e.Handled=true;}
  }
  private void RenderPage()
  {
   MenuBody.Children.Clear(); PopupSurface.Width=350;
   switch(_page) {case "appearance":RenderAppearance();break;case "devices":RenderDevices();break;case "third_party":RenderThirdParty();break;case "about_author":RenderAboutAuthor();break;default:RenderAccount();break;}
   if(!string.IsNullOrEmpty(_snapshot.Status))
   {
    var status = Text(_snapshot.Status,12,Muted); status.TextWrapping=TextWrapping.Wrap; status.Margin=new Thickness(12,8,12,4);MenuBody.Children.Add(status);
   }
  }
  private static Brush Muted => new SolidColorBrush(Color.FromRgb(114,120,129));
  private static TextBlock Text(string value,double size=14,Brush color=null,bool bold=false) => new() { Text=value??string.Empty,FontSize=size,Foreground=color??new SolidColorBrush(Color.FromRgb(38,41,47)),FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,VerticalAlignment=VerticalAlignment.Center };
  private Border Group(StackPanel panel) {var b=new Border {Background=Brushes.White,CornerRadius=new CornerRadius(9),Padding=new Thickness(7),Margin=new Thickness(0,0,0,8),Child=panel};MenuBody.Children.Add(b);return b;}
  private Path Icon(string resource,string fallback=null)
  {
   if(resource=="AuthAlipayLogo") return new Path {Data=(Geometry)FindResource(resource),Fill=(Brush)FindResource("AuthAlipayBlue"),
    Width=18,Height=18,Stretch=Stretch.Uniform,Margin=new Thickness(0,0,12,0),VerticalAlignment=VerticalAlignment.Center};
   var data=TryFindResource(resource) as Geometry;
   data ??= Geometry.Parse(fallback ?? resource switch
   {
    "IconLucideUser" => "M8 7A4 4 0 1 0 16 7A4 4 0 1 0 8 7 M4 21V18C4 12 20 12 20 18V21",
    "IconLucideInfo" => "M12 2A10 10 0 1 0 12 22A10 10 0 1 0 12 2 M12 11V17 M12 7V7.1",
    "IconUserLogout" => "M10 3H4V21H10 M9 12H21 M17 8L21 12L17 16",
    "IconLucideChevronLeft" => "M15 6L9 12L15 18",
    "IconLucideRotateCcw" => "M3 12A9 9 0 1 0 6 5 M3 3V9H9",
    "IconLucideRefreshCw" => "M21 12A9 9 0 1 1 18 5 M21 3V9H15",
    "IconLucideCopy2" => "M9 9H19V21H9Z M5 15H3V3H13V7",
    "IconLucideBookOpen" => "M3 4H9L12 6L15 4H21V20H15L12 22L9 20H3Z M12 6V22",
    "IconLucideLink" => "M10 13A5 5 0 0 0 7 5L3 9A5 5 0 0 0 10 16 M14 11A5 5 0 0 0 17 19L21 15A5 5 0 0 0 14 8 M8 16L16 8",
    "IconLucidePalette" => "M12 3C1 3 1 20 12 20C16 20 11 14 16 14C25 14 20 3 12 3 M7 9L7 10 M12 6L12 7 M17 9L17 10",
    _ => "M3 4H21V17H3Z M8 21H16 M12 17V21"
   });
   return new Path {Data=data,Stroke=new SolidColorBrush(Color.FromRgb(87,93,102)),StrokeThickness=1.6,StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,StrokeLineJoin=PenLineJoin.Round,Width=18,Height=18,Stretch=Stretch.Uniform,Margin=new Thickness(0,0,12,0),VerticalAlignment=VerticalAlignment.Center};
  }
  private Button Row(StackPanel group,string title,string icon,Action clicked,string trailing=null,bool arrow=false,string key=null)
  {
   var grid=new Grid();grid.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});grid.ColumnDefinitions.Add(new ColumnDefinition());grid.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});grid.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
   var symbol=Icon(icon,icon=="bell"?"M5 17L7 14V9C7 2 17 2 17 9V14L19 17H5 M10 20Q12 23 14 20":null);grid.Children.Add(symbol);
   var label=Text(title);Grid.SetColumn(label,1);grid.Children.Add(label);
   if(trailing!=null) {var value=Text(trailing,12,Muted);value.Margin=new Thickness(8,0,arrow?8:0,0);Grid.SetColumn(value,2);grid.Children.Add(value);}
   if(arrow) {var chevron=Icon("IconLucideChevronRight","M9 6L15 12L9 18");chevron.Width=12;chevron.Height=12;chevron.Margin=new Thickness(0);Grid.SetColumn(chevron,3);grid.Children.Add(chevron);}
   var button=new Button{Style=(Style)FindResource("UserButton"),Content=grid,Tag=key??title};System.Windows.Automation.AutomationProperties.SetName(button,title+(trailing==null?"":"，"+trailing));button.Click+=(_,_)=>clicked();group.Children.Add(button);return button;
  }
  private static void Divider(StackPanel group) => group.Children.Add(new Border {Height=1,Background=new SolidColorBrush(Color.FromRgb(235,237,240)),Margin=new Thickness(10,5,10,5)});
  private void PageTitle(string title)
  {
   var panel=new StackPanel();Row(panel,title,"IconLucideChevronLeft",()=>Navigate("account"),key:"back");Group(panel);
  }
  private void RenderAccount()
  {
   var profile=new StackPanel();var identity=new Grid{Margin=new Thickness(10,10,10,10)};identity.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});identity.ColumnDefinitions.Add(new ColumnDefinition());identity.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
   var avatar=new Border{Width=42,Height=42,CornerRadius=new CornerRadius(21),Background=new SolidColorBrush(Color.FromRgb(234,230,225)),Margin=new Thickness(0,0,12,0),Child=Text(AvatarInitial,_snapshot.IsAuthenticated && !string.IsNullOrWhiteSpace(_snapshot.Username)?18:14,Muted,true)};((TextBlock)avatar.Child).HorizontalAlignment=System.Windows.HorizontalAlignment.Center;identity.Children.Add(avatar);
   var names=new StackPanel{VerticalAlignment=VerticalAlignment.Center};var name=Text(_snapshot.IsAuthenticated?(_snapshot.Username??"账号"):"未登录",17,null,true);name.TextTrimming=TextTrimming.CharacterEllipsis;names.Children.Add(name);var detail=Text(_snapshot.IsAuthenticated?"已登录":"登录后查看账号信息",12,Muted);detail.Margin=new Thickness(0,5,0,0);names.Children.Add(detail);Grid.SetColumn(names,1);identity.Children.Add(names);
   if(_snapshot.IsAuthenticated)
   {
    var symbol=new Path{Data=(Geometry)FindResource("UserAccountRefreshIcon"),StrokeThickness=1.6,StrokeStartLineCap=PenLineCap.Round,
     StrokeEndLineCap=PenLineCap.Round,StrokeLineJoin=PenLineJoin.Round,Stretch=Stretch.Uniform,Width=18,Height=18};
    symbol.SetBinding(Shape.StrokeProperty,new System.Windows.Data.Binding("Foreground"){RelativeSource=new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor,typeof(Button),1)});
    var refresh=new Button{Style=(Style)FindResource("UserIconButton"),Content=symbol,Margin=new Thickness(8,0,0,0),
     HorizontalContentAlignment=System.Windows.HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,IsEnabled=!_snapshot.Refreshing,
     ToolTip=_snapshot.Refreshing?"正在刷新…":"刷新账号信息",Tag="refresh"};
    System.Windows.Automation.AutomationProperties.SetName(refresh,"刷新账号信息");
    ToolTipService.SetShowOnDisabled(refresh,true);refresh.Click+=(_,_)=>Request("refresh",null,false);Grid.SetColumn(refresh,2);identity.Children.Add(refresh);
   }
   else
   {
    var login=new Button{Style=(Style)FindResource("AuthButton"),Content="登录",Height=34,MinWidth=64,Padding=new Thickness(14,0,14,0),
     Margin=new Thickness(12,0,0,0),VerticalAlignment=VerticalAlignment.Center,Tag="login"};
    System.Windows.Automation.AutomationProperties.SetName(login,"登录账号");
    login.Click+=(_,_)=>Request("login");Grid.SetColumn(login,2);identity.Children.Add(login);
   }
   profile.Children.Add(identity);Group(profile);
   var license=new StackPanel();
   var plan = _snapshot.LicenseType switch { "small_team"=>"小团队版", "large_team"=>"大团队版", "trial" when _snapshot.IsVip==true=>"VIP 会员", "trial"=>"免费试用", "pro"=>"专业版", "enterprise"=>"企业版", "basic" or "free"=>"基础版", _ when _snapshot.IsVip==true=>"VIP 会员", _=>"套餐待刷新" };
   var active=_snapshot.IsAuthenticated&&_snapshot.HasValidSession;
   var paid=_snapshot.IsAuthenticated && (_snapshot.LicenseType is "small_team" or "large_team" or "pro" or "enterprise" || _snapshot.IsVip==true);
   var grid=new Grid{Margin=new Thickness(10,14,10,14)};grid.ColumnDefinitions.Add(new ColumnDefinition());grid.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
   var info=new StackPanel();info.Children.Add(Text(_snapshot.IsAuthenticated?plan:"VIP 会员",16,null,true));
   var remaining = Math.Max(0,_snapshot.RemainingDays);
   var status = !_snapshot.IsAuthenticated?"查看套餐与权益":!active?"已到期":
    _snapshot.ExpiresAt.HasValue||(_snapshot.LicenseType=="trial"&&!paid)?(remaining>0?$"剩余 {remaining} 天":"今日到期"):
    paid||_snapshot.LicenseType!=null?"长期有效":"有效期待刷新";
   var countdown=active&&(_snapshot.ExpiresAt.HasValue||(_snapshot.LicenseType=="trial"&&!paid));
   var caption=Text(status,countdown?13:12,countdown?null:Muted);caption.FontWeight=countdown?FontWeights.Medium:FontWeights.Normal;
   caption.Margin=new Thickness(0,7,12,0);caption.TextTrimming=TextTrimming.CharacterEllipsis;
   var details=new List<string>();
   if(_snapshot.LicenseType=="trial"&&!paid)
    details.Add(_snapshot.RegistrationTrialDays is >0?$"注册赠送 {_snapshot.RegistrationTrialDays} 天":"注册赠送试用");
   if(_snapshot.ExpiresAt.HasValue)details.Add($"到期 {_snapshot.ExpiresAt:yyyy.MM.dd}");
   if(details.Count>0)caption.ToolTip=string.Join(Environment.NewLine,details);
   info.Children.Add(caption);
   if(_snapshot.IsAuthenticated&&_snapshot.ExpiresAt.HasValue)
   {
    var expiry=Text($"{_snapshot.ExpiresAt:yyyy.MM.dd} 到期",12,Muted);
    expiry.Margin=new Thickness(0,3,12,0);expiry.TextTrimming=TextTrimming.CharacterEllipsis;
    info.Children.Add(expiry);
   }
   grid.Children.Add(info);
   var renew=new Button{Content=paid?"续费会员":"开通会员",Style=(Style)FindResource("UserMembershipButton"),Tag="renew"};
   renew.Click+=(_,_)=>Request("renew");Grid.SetColumn(renew,1);grid.Children.Add(renew);license.Children.Add(grid);Group(license);
   var menu=new StackPanel();
   Row(menu,"消息","bell",()=>Request("notices"),_snapshot.UnreadCount>0?$"{_snapshot.UnreadCount} 条未读":null,true);
   Row(menu,"外观","IconLucidePalette",()=>Navigate("appearance"),_snapshot.ThemeName,true);
   Row(menu,"检查更新","IconLucideRefreshCw",()=>Request("update"),"V"+_snapshot.Version);
   if(_snapshot.IsAuthenticated)
   {
    Divider(menu);
    Row(menu,"设备","IconLucideMonitor",()=>Navigate("devices"),arrow:true,key:"devices");
    Row(menu,"第三方账号","IconLucideLink",()=>Navigate("third_party"),
     _snapshot.AlipayRefreshing?"查询中…":_snapshot.AlipayBound==true?"支付宝已绑定":_snapshot.AlipayBound==false?"未绑定":
      string.IsNullOrEmpty(_snapshot.AlipayQueryError)?null:"查询未完成",true,key:"third_party");
   }
   Divider(menu);
   Row(menu,"关于作者","IconLucideInfo",()=>Navigate("about_author"),arrow:true,key:"about_author");
   Group(menu);
   if(_snapshot.IsAuthenticated){var footer=new StackPanel();Row(footer,"退出登录","IconUserLogout",()=>Request("logout"));Group(footer);}
  }
  private void RenderAppearance()
  {
   PageTitle("外观");var options=new StackPanel();var description=Text("整体图标配色",12,Muted);description.Margin=new Thickness(12,6,12,8);options.Children.Add(description);
   foreach(var theme in _snapshot.Themes??Array.Empty<UserCenterTheme>())
   {
    var selected=string.Equals(theme.Hex,_snapshot.ThemeHex,StringComparison.OrdinalIgnoreCase);
    var row=Row(options,theme.Name,"IconLucidePalette",()=>Request("theme",theme.Hex,false),selected?"当前":null,key:"theme:"+theme.Hex);
    var grid=(Grid)row.Content;grid.Children.RemoveAt(0);var swatch=new Border{Width=18,Height=18,CornerRadius=new CornerRadius(9),Background=(Brush)new BrushConverter().ConvertFromString(theme.Hex),Margin=new Thickness(0,0,12,0)};grid.Children.Add(swatch);if(selected)row.Background=new SolidColorBrush(Color.FromRgb(242,243,245));
   }
   Divider(options);Row(options,"自定义配色…","IconLucidePalette",()=>Request("custom_theme"));Row(options,"恢复默认","IconLucideRotateCcw",()=>Request("theme","#917878",false));Group(options);
  }
  private void RenderDevices()
  {
   PageTitle("设备");var info=new StackPanel{Margin=new Thickness(12,6,12,6)};
   foreach(var pair in new[]{("设备绑定",_snapshot.DeviceSummary??"正在读取…"),("剩余解绑次数",_snapshot.ResetCount+" 次")})
   {info.Children.Add(Text(pair.Item1,12,Muted));var value=Text(pair.Item2,14);value.TextWrapping=TextWrapping.Wrap;value.Margin=new Thickness(0,5,0,16);info.Children.Add(value);}
   Group(info);var actions=new StackPanel();
   var copy=Row(actions,"复制硬件 ID","IconLucideCopy2",()=>Request("copy_hardware",null,false));copy.IsEnabled=!string.IsNullOrWhiteSpace(_snapshot.HardwareId);Row(actions,"解绑设备…","IconLucideMonitor",()=>Request("unbind"));Group(actions);
  }
  private void RenderThirdParty()
  {
   PageTitle("第三方账号");
   var accounts=new StackPanel();
   var state=_snapshot.AlipayRefreshing?"查询中…":_snapshot.AlipayBound==true?"已绑定":_snapshot.AlipayBound==false?"未绑定":"暂未获取";
   var identity=new Grid{Margin=new Thickness(12,10,12,10)};identity.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});identity.ColumnDefinitions.Add(new ColumnDefinition());identity.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
   identity.Children.Add(Icon("AuthAlipayLogo"));var provider=Text("支付宝");Grid.SetColumn(provider,1);identity.Children.Add(provider);var status=Text(state,12,Muted);Grid.SetColumn(status,2);identity.Children.Add(status);accounts.Children.Add(identity);
   if(_snapshot.AlipayBound==false)
    Row(accounts,"绑定支付宝","AuthAlipayLogo",()=>Request("bind_alipay"),"扫码绑定",true,key:"bind_alipay").IsEnabled=!_snapshot.AlipayRefreshing;
   if(!string.IsNullOrEmpty(_snapshot.AlipayQueryError))
   {var error=Text(_snapshot.AlipayQueryError,12,Muted);error.TextWrapping=TextWrapping.Wrap;error.Margin=new Thickness(12,4,12,10);accounts.Children.Add(error);}
   Row(accounts,_snapshot.AlipayRefreshing?"正在查询…":"刷新绑定状态","IconLucideRefreshCw",()=>Request("load_third_party",null,false),key:"load_third_party").IsEnabled=!_snapshot.AlipayRefreshing;
   if(_snapshot.AlipayBound==true)
   {
    var hint=Text("下次可使用支付宝扫码登录",12,Muted);hint.Margin=new Thickness(12,4,12,10);accounts.Children.Add(hint);
    Row(accounts,"解绑支付宝","IconLucideLink",()=>Request("unbind_alipay"),arrow:true,key:"unbind_alipay").IsEnabled=!_snapshot.AlipayRefreshing;
   }
   if(_snapshot.PasswordConfigured==false)
   {Divider(accounts);Row(accounts,"设置登录密码","IconLucideUser",()=>Request("set_login_password"),arrow:true);}
   Group(accounts);
  }
  private void RenderAboutAuthor()
  {
   PageTitle("关于作者");
   var contact=new StackPanel{Margin=new Thickness(12,8,12,4)};
   contact.Children.Add(Text("微信",14,null,true));
   try
   {
    if(_authorWechat==null)
    {
     var image=new System.Windows.Media.Imaging.BitmapImage();image.BeginInit();
     image.UriSource=new Uri("pack://application:,,,/CanvasCast;component/wechat.png",UriKind.Absolute);
     image.CacheOption=System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;image.EndInit();image.Freeze();
     // 当前新联系图中的二维码与白色静区；更换原图时同步核对该区域。
     var cropped=new System.Windows.Media.Imaging.CroppedBitmap(image,new Int32Rect(124,402,712,712));
     cropped.Freeze();_authorWechat=cropped;
    }
    var qr=new System.Windows.Controls.Image{Source=_authorWechat,Width=250,Height=250,Stretch=Stretch.Uniform,Margin=new Thickness(0,12,0,8)};
    RenderOptions.SetBitmapScalingMode(qr,BitmapScalingMode.HighQuality);
    System.Windows.Automation.AutomationProperties.SetName(qr,"作者微信二维码");contact.Children.Add(qr);
    var hint=Text("扫码添加微信",12,Muted);hint.HorizontalAlignment=System.Windows.HorizontalAlignment.Center;hint.Margin=new Thickness(0,0,0,12);contact.Children.Add(hint);
   }
   catch
   {var error=Text("微信二维码暂未加载，请通过邮箱联系",12,Muted);error.TextWrapping=TextWrapping.Wrap;error.Margin=new Thickness(0,12,0,20);contact.Children.Add(error);}
   Divider(contact);contact.Children.Add(Text("邮箱",12,Muted));
   Row(contact,AuthorEmail,"IconLucideCopy2",CopyAuthorEmail,"复制",key:"copy_author_email");
   Group(contact);
  }
  private void CopyAuthorEmail() => Request("copy_author_email",null,false);
 }
}
