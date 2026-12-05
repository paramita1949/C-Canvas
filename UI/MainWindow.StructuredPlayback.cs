using System;
using System.Threading.Tasks;
using ImageColorChanger.Database.Models.Enums;
using ImageColorChanger.Services.Implementations;
using ImageColorChanger.Services.OnlineScores;

namespace ImageColorChanger.UI
{
    public partial class MainWindow
    {
        private StructuredScorePagePlaybackService _structuredPageTransport;
        private bool IsStructuredScoreActive => !_structuredShowingImage &&
            _structuredScore != null && _structuredScoreAnchor == _imagePath && !_isLyricsMode && !_isBibleMode;
        private bool IsStructuredScorePaged => IsStructuredScoreActive && UsesStructuredScoreOriginalMode(_structuredScore);
        private int _structuredScoreOriginalTopScalePercent = 100;
        private int EffectiveOriginalTopScalePercent => _structuredScoreForcedOriginal
            ? _structuredScoreOriginalTopScalePercent : _originalTopScalePercent;
        private PlaybackMode CurrentImagePlaybackMode => IsStructuredScoreActive
            ? (IsStructuredScorePaged ? PlaybackMode.Original : PlaybackMode.Keyframe)
            : (_originalMode ? PlaybackMode.Original : PlaybackMode.Keyframe);

        private void ConfigureStructuredScoreTransport()
        {
            if (_playbackServiceFactory == null) return;
            if (!IsStructuredScorePaged || _structuredCurrentView == null || _currentImageId <= 0)
            { _playbackServiceFactory.StructuredPages = null; return; }
            string identity = _structuredScoreAnchor + "|" + _structuredScore.CacheKey();
            if (_structuredPageTransport?.Identity != identity)
            {
                string key = "StructuredPagePlayback.v1." + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                    System.Text.Encoding.UTF8.GetBytes(identity)));
                string anchor = _structuredScoreAnchor;
                var view = _structuredCurrentView;
                _structuredPageTransport = new StructuredScorePagePlaybackService(_currentImageId, identity, view.Paths.Count,
                    () => _structuredScore.Page, async page =>
                    {
                        if (!IsStructuredScorePaged || _structuredScoreAnchor != anchor || !ReferenceEquals(view, _structuredCurrentView)) return false;
                        if (page == _structuredScore.Page) return true;
                        return await TryShowStructuredScorePageAsync(page);
                    }, () => DatabaseManagerService.GetUISetting(key, "[]"),
                    value => DatabaseManagerService.SaveUISetting(key, value));
            }
            _playbackServiceFactory.StructuredPages = _structuredPageTransport;
        }
        private async Task CompleteStructuredScorePageNavigationAsync(
            StructuredScorePagePlaybackService transport, int previousPage, bool forward)
        {
            if (transport == null || !ReferenceEquals(transport, _structuredPageTransport) ||
                !transport.IsRecording || !IsStructuredScorePaged || _structuredCurrentView == null) return;
            int page = _structuredScore.Page;
            bool wrapped = forward && previousPage == _structuredCurrentView.Paths.Count - 1 && page == 0;
            if (!wrapped)
            {
                await transport.RecordTimingAsync(page);
                return;
            }
            // 回首后提交末页时间，经完整VM入口启动播放；不把第一页再录到脚本末尾。
            if (_playbackViewModel?.IsRecording == true)
            {
                await _playbackViewModel.StopRecordingCommand.ExecuteAsync(null);
                if (!transport.IsRecording && ReferenceEquals(transport, _structuredPageTransport) && IsStructuredScorePaged)
                    await StartOriginalModePlaybackAsync();
            }
        }
        private async Task StopStructuredScoreTransportAsync()
        {
            if (_playbackViewModel?.IsRecording == true)
                await _playbackViewModel.StopRecordingCommand.ExecuteAsync(null);
            if (_playbackViewModel?.IsPlaying == true)
                await _playbackViewModel.StopPlaybackCommand.ExecuteAsync(null);
            if (_structuredPageTransport != null)
            {
                await _structuredPageTransport.StopRecordingAsync();
                await _structuredPageTransport.StopPlaybackAsync();
            }
            if (_playbackServiceFactory != null) _playbackServiceFactory.StructuredPages = null;
        }
        private void UpdateStructuredScoreTransportMode()
        {
            ConfigureStructuredScoreTransport();
            if (_playbackViewModel != null && _currentImageId > 0)
                _ = _playbackViewModel.SetCurrentImageAsync(_currentImageId, CurrentImagePlaybackMode);
        }
    }
}
