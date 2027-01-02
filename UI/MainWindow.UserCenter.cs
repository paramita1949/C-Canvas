using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using ImageColorChanger.Services;
using ImageColorChanger.UI.Controls;
using MessageBox = System.Windows.MessageBox;

namespace ImageColorChanger.UI
{
 public partial class MainWindow
 {
  private readonly HashSet<string> _readClientNoticeKeys = new(StringComparer.Ordinal);
  private string _userCenterHardwareId;
  private string _userCenterStatus;
  private bool _userCenterRefreshing;
  private bool _alipayUnbinding;
  private bool _alipayRefreshing;
  private long _alipayRefreshRevision;
  private string _alipayQueryError;

  private void RefreshUserCenter()
  {
   if(UserCenter==null || _authService==null) return;
   if(!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(RefreshUserCenter));return; }
   var currentTheme=IconColorPresets.FirstOrDefault(t=>string.Equals(t.Hex,_currentGlobalIconColorHex,StringComparison.OrdinalIgnoreCase));
   var now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
   var notices=BuildUserCenterNotices(now);
   _clientNoticeListWindow?.UpdateMessages(notices);
   UserCenter.UpdateSnapshot(new UserCenterSnapshot
   {
    IsAuthenticated=_authService.IsAuthenticated,HasValidSession=_authService.HasValidSession,Username=_authService.Username,AlipayBound=_authService.AlipayBound,
    AlipayRefreshing=_alipayRefreshing && _alipayRefreshRevision==_authService.AuthenticationRevision,
    AlipayQueryError=_alipayRefreshRevision==_authService.AuthenticationRevision?_alipayQueryError:null,
    PasswordConfigured=_authService.AlipayPasswordConfigured,
    IsVip=_authService.AccountIsVip,RegistrationTrialDays=_authService.RegistrationTrialDays,
    Version=UpdateService.GetCurrentVersion(),ThemeName=currentTheme.Name??"自定义配色",ThemeHex=_currentGlobalIconColorHex,
    RemainingDays=_authService.RemainingDays,ExpiresAt=_authService.ExpiresAt,ResetCount=_authService.ResetDeviceCount,LicenseType=_authService.AccountLicenseType,
    DeviceSummary=_authService.DeviceBindingInfo is {} device?$"已绑定 {device.BoundDevices} / {device.MaxDevices} 台，剩余可绑定 {device.RemainingSlots} 台":"尚未获取设备信息",
    HardwareId=_userCenterHardwareId,Refreshing=_userCenterRefreshing,Status=_userCenterStatus,
    Themes=IconColorPresets.Select(t=>new UserCenterTheme{Name=t.Name,Hex=t.Hex}).ToList(),
    Notices=notices
   });
  }
  private System.Collections.Generic.List<UserCenterNotice> BuildUserCenterNotices(long now) => _clientNoticeHistory.Values
   .Where(n=>(n.IsPublic||n.Username==_authService.Username)&&(!n.ExpiresAt.HasValue||n.ExpiresAt<=0||n.ExpiresAt>now))
   .OrderBy(n=>_readClientNoticeKeys.Contains(n.NoticeKey)).ThenByDescending(n=>n.IsUrgent).ThenByDescending(n=>n.Content?.Priority??0)
   .Select(n=>new UserCenterNotice{Key=n.NoticeKey,Title=n.Title,Summary=UserCenterSummary(n.Message),ImageUrl=n.Content?.ImageUrl,
    IsRead=_readClientNoticeKeys.Contains(n.NoticeKey),IsUrgent=n.IsUrgent}).ToList();
  private static string UserCenterSummary(string message) => System.Text.RegularExpressions.Regex.Replace(
   System.Text.RegularExpressions.Regex.Replace(message??string.Empty,@"(?m)^#{1,6}\s+|\*\*",string.Empty),@"\[([^\]]+)\]\([^\)]+\)","$1");
  private ClientNoticeDisplayItem WithUserCenterReadState(ClientNoticeDisplayItem item) => new()
  {
   IsPublic=item.IsPublic,Title=item.Title,Message=item.Message,NoticeKey=item.NoticeKey,Username=item.Username,Content=item.Content,ExpiresAt=item.ExpiresAt,IsEligible=item.IsEligible,
   ReportEventAsync=async(type,action)=>
   {
    if(type=="shown" && (item.IsPublic||item.Username==_authService.Username)) {_readClientNoticeKeys.Add(item.NoticeKey);RefreshUserCenter();}
    if(item.ReportEventAsync!=null) await item.ReportEventAsync(type,action);
   }
  };
  private async void UserCenter_ActionRequested(object sender,UserCenterActionEventArgs e)
  {
   try
   {
    _userCenterStatus=null;
    switch(e.Action)
    {
     case "login": OpenUserLogin();break;
     case "renew": OpenPaymentWindowFromUserMenu(this);break;
     case "theme": ApplyGlobalIconColor(e.Value,true,true);break;
     case "custom_theme": ShowCustomIconColorPicker();break;
     case "copy_author_email":
      System.Windows.Clipboard.SetText(UserCenterView.AuthorEmail);_userCenterStatus="邮箱已复制";RefreshUserCenter();break;
     case "update": await OpenVersionUpgradeAsync();break;
     case "load_devices": _userCenterHardwareId=_authService.IsAuthenticated?_authService.GetCurrentHardwareId():null;RefreshUserCenter();break;
     case "load_third_party": await RefreshUserCenterAlipayAsync();break;
     case "bind_alipay": OpenAlipayBinding();break;
     case "unbind_alipay": await UnbindUserCenterAlipayAsync();break;
     case "set_login_password":
      if(_authService.IsAuthenticated){var passwordWindow=new LoginPasswordWindow(_mainWindowServices.GetRequired<Services.Interfaces.IAuthFacade>()){Owner=this};
       if(passwordWindow.ShowDialog()==true)_userCenterStatus="登录密码已设置";RefreshUserCenter();}break;
     case "copy_hardware": if(_authService.IsAuthenticated&&!string.IsNullOrEmpty(_userCenterHardwareId)){System.Windows.Clipboard.SetText(_userCenterHardwareId);_userCenterStatus="硬件 ID 已复制";RefreshUserCenter();}break;
     case "refresh": await RefreshUserCenterAccountAsync();break;
     case "unbind": if(_authService.IsAuthenticated)UnbindDeviceWithConfirm();break;
     case "logout":
      if(_authService.IsAuthenticated && MessageBox.Show(this,"确认退出当前账号？","退出登录",MessageBoxButton.YesNo,MessageBoxImage.Question)==MessageBoxResult.Yes){_authService.Logout();UpdateAuthUI();}break;
     case "notices": OpenUserCenterNoticeCenter();break;
     case "notice": OpenUserCenterNotice(e.Value);break;
    }
   }
   catch(Exception ex){_userCenterStatus="操作未完成，请重试。";RefreshUserCenter();ShowStatus("用户菜单："+ex.Message);}
  }
  private async Task RefreshUserCenterAccountAsync()
  {
   if(_userCenterRefreshing||!_authService.IsAuthenticated)return;
   _userCenterRefreshing=true;RefreshUserCenter();var revision=_authService.AuthenticationRevision;
   try
   {
    var ok=await _authService.RefreshAccountInfoAsync();
    if(revision!=_authService.AuthenticationRevision)return;
    _userCenterStatus=ok?"账号信息已刷新":"连接未成功，保留当前账号信息";
   }
   finally{_userCenterRefreshing=false;RefreshUserCenter();}
  }
  private async Task RefreshUserCenterAlipayAsync()
  {
   if(!_authService.IsAuthenticated)return;
   var revision=_authService.AuthenticationRevision;
   if(_alipayRefreshing && _alipayRefreshRevision==revision)return;
   _alipayRefreshing=true;_alipayRefreshRevision=revision;_alipayQueryError=null;RefreshUserCenter();
   try
   {
    using var cancellation=new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(20));
    var result=await _authService.RefreshAlipayBindingAsync(cancellation.Token);
    if(revision!=_authService.AuthenticationRevision)return;
    if(!result.success)_alipayQueryError=result.message;
   }
   finally
   {
    if(_alipayRefreshRevision==revision){_alipayRefreshing=false;RefreshUserCenter();}
   }
  }
  private async Task UnbindUserCenterAlipayAsync()
  {
   if(_alipayUnbinding || !_authService.IsAuthenticated)return;
   _alipayUnbinding=true;
   try
   {
    var revision=_authService.AuthenticationRevision;
    using var cancellation=new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(25));
    var state=await _authService.RefreshAlipayBindingAsync(cancellation.Token);
    if(revision!=_authService.AuthenticationRevision)return;
    if(!state.success){_userCenterStatus=state.message;return;}
    if(_authService.AlipayBound!=true){_userCenterStatus="当前账号未绑定支付宝";return;}
    if(_authService.AlipayPasswordConfigured!=true){_userCenterStatus="请先设置登录密码，再解绑支付宝";return;}
    if(MessageBox.Show(this,"解绑后，请使用账号密码登录。会员和设备保持不变。是否解绑支付宝？",
       "解绑支付宝",MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes)return;
    if(revision!=_authService.AuthenticationRevision)return;
    var result=await _authService.UnbindAlipayAsync(cancellation.Token);
    if(revision==_authService.AuthenticationRevision)_userCenterStatus=result.message;
   }
   finally{_alipayUnbinding=false;RefreshUserCenter();}
  }
  private void OpenAlipayBinding()
  {
   if(!_authService.IsAuthenticated)return;
   if(_authService.AlipayBound==true){ShowToast("当前账号已绑定支付宝，可在登录窗口使用支付宝登录");return;}
   var window=new AlipayAuthWindow(_mainWindowServices.GetRequired<Services.Interfaces.IAuthFacade>(),true,_authService.Username){Owner=this};
   if(window.ShowDialog()==true&&window.AuthorizationSucceeded)_userCenterStatus="支付宝已绑定";
   RefreshUserCenter();
  }
  private void OpenUserCenterNoticeCenter()
  {
   if(_clientNoticeShutdown)return;
   if(_clientNoticeListWindow!=null)
   {
    if(WindowState==WindowState.Minimized||!IsVisible)_clientNoticeListWindow.Owner=null;
    if(_clientNoticeListWindow.WindowState==WindowState.Minimized)_clientNoticeListWindow.WindowState=WindowState.Normal;
    if(!_clientNoticeListWindow.IsVisible)_clientNoticeListWindow.Show();RefreshUserCenter();_clientNoticeListWindow.Activate();return;
   }
   var window=new NoticeCenterWindow();
   if(WindowState==WindowState.Minimized||!IsVisible)window.WindowStartupLocation=WindowStartupLocation.CenterScreen;
   else window.Owner=this;
   _clientNoticeListWindow=window;
   window.MessageRequested+=OpenUserCenterNotice;
   window.Closed+=(_,_)=>{window.MessageRequested-=OpenUserCenterNotice;if(ReferenceEquals(_clientNoticeListWindow,window))_clientNoticeListWindow=null;};
   RefreshUserCenter();window.Show();
  }
  private void OpenUserCenterNotice(string key)
  {
   if(_clientNoticeShutdown)return;
   if(!_clientNoticeHistory.TryGetValue(key??string.Empty,out var notice)||(!notice.IsPublic&&(!_authService.IsAuthenticated||notice.Username!=_authService.Username)))return;
   if(notice.ExpiresAt>0&&notice.ExpiresAt<=DateTimeOffset.UtcNow.ToUnixTimeSeconds()){RefreshUserCenter();return;}
   if(_clientNoticeWindow!=null)
   {
    if(_clientNoticeWindow.CurrentNoticeKey==key||_clientNoticeWindow.CurrentNoticeIsUrgent){_clientNoticeWindow.Activate();return;}
    _clientNoticeWindow.Close();
   }
   var window=CreateClientNoticeWindow(new[]{notice},notice.IsUrgent);TrackClientNoticeWindow(window);
   window.Show();EnsureClientNoticeTimer();
  }
 }
}
