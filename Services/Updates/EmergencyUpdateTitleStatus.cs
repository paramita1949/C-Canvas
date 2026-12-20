using System;

namespace ImageColorChanger.Services.Updates
{
    /// <summary>只映射现有更新会话和下载字节，不决定版本、安装或重启。</summary>
    internal sealed class EmergencyUpdateTitleStatus
    {
        private string version;
        private bool emergency;
        private UpdateSessionState state;
        private long received, total;
        internal bool HasStatus => version != null;
        internal void Begin(string target,bool isEmergency=true)
        { version=target;emergency=isEmergency;state=UpdateSessionState.Offered;received=total=0; }
        internal void Clear() { version=null;received=total=0; }
        internal void ChangeState(UpdateSessionState value) { state=value; }
        internal void Report(long downloaded,long size)
        {
            if(!HasStatus||state!=UpdateSessionState.Downloading)return;
            received=Math.Max(0,downloaded);total=Math.Max(0,size);
        }
        internal string Compose(string fallback)
        {
            if(!HasStatus)return fallback;
            string status=state switch
            {
                UpdateSessionState.Offered or UpdateSessionState.Checking => "正在准备下载",
                UpdateSessionState.Downloading => total>0
                    ? $"正在下载 {Math.Clamp((double)received/total*100,0,100):F0}%（{UpdateService.FormatFileSize(received)} / {UpdateService.FormatFileSize(total)}）"
                    : $"正在下载（已下载 {UpdateService.FormatFileSize(received)}）",
                UpdateSessionState.PackageVerified => "下载已校验，正在准备更新",
                UpdateSessionState.WaitingForSafePoint => "等待当前操作结束后更新",
                UpdateSessionState.Preparing => "正在确认更新并准备重启",
                UpdateSessionState.HandingOff => "正在准备重启更新",
                UpdateSessionState.Installing => "正在重启更新",
                UpdateSessionState.VerifyingStartup => "正在验证更新后的启动",
                UpdateSessionState.Committed => "更新完成",
                UpdateSessionState.RollingBack => "更新未完成，正在恢复旧版",
                UpdateSessionState.RolledBack => "已恢复旧版",
                UpdateSessionState.Cancelled => "更新已取消",
                UpdateSessionState.RecoveryRequired => "更新需要恢复，请检查提示",
                _ => "更新未完成，请重试"
            };
            return $"咏慕投影 | {(emergency?"紧急更新":"更新")} V{version}：{status}";
        }
    }
}
