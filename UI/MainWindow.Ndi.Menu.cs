using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using ImageColorChanger.Core;
using ImageColorChanger.Services.Ndi;
using ImageColorChanger.Services.Ndi.Audio;
using ImageColorChanger.Services.Projection.Output;
using WpfBrushes = System.Windows.Media.Brushes;

namespace ImageColorChanger.UI
{
    /// <summary>
    /// MainWindow NDI 菜单开关与选项
    /// </summary>
    public partial class MainWindow
    {
        private const string NdiOfficialDownloadUrl = "https://ndi.link/NDIRedistV6";
        private static readonly TimeSpan NdiDiscoveryDuration = TimeSpan.FromMinutes(2);
        private static readonly TimeSpan NdiDiscoveryInterval = TimeSpan.FromSeconds(5);
        private System.Windows.Threading.DispatcherTimer _ndiDiscoveryTimer;
        private DateTime _ndiDiscoveryStartedAtUtc = DateTime.MinValue;

        internal MenuItem BuildNdiSubMenu()
        {
            var ndiMenu = new MenuItem { Header = "NDI网络流" };
            Services.Automation.CanvasMcpUiActionService.SetRequiredFeatures(ndiMenu, Services.Licensing.PremiumFeature.Ndi);
            var openControlCenterItem = new MenuItem { Header = "NDI控制台" };
            var quickEnableItem = new MenuItem { Header = "NDI开启", IsCheckable = true };
            var runtimeStatusItem = new MenuItem { Header = "未连接", IsEnabled = false, Foreground = WpfBrushes.Gray };

            void RefreshUi()
            {
                quickEnableItem.IsChecked = _configManager?.ProjectionNdiEnabled == true;
                bool ndiAllowed = TryGetPremiumFeatureUiState(Services.Licensing.PremiumFeature.Ndi, out string deniedToolTip);
                ndiMenu.IsEnabled = ndiAllowed;
                ndiMenu.ToolTip = ndiAllowed ? null : deniedToolTip;
                openControlCenterItem.IsEnabled = ndiAllowed;
                openControlCenterItem.ToolTip = ndiAllowed ? null : deniedToolTip;
                quickEnableItem.IsEnabled = ndiAllowed;
                quickEnableItem.ToolTip = ndiAllowed ? null : deniedToolTip;
                UpdateNdiRuntimeStatusItem(runtimeStatusItem);
            }

            openControlCenterItem.Click += (_, _) => ShowNdiControlCenterDialog();
            quickEnableItem.Click += (_, _) =>
            {
                if (_configManager == null)
                {
                    return;
                }

                if (quickEnableItem.IsChecked && !TryRequirePremiumFeature(Services.Licensing.PremiumFeature.Ndi))
                {
                    quickEnableItem.IsChecked = false;
                    return;
                }

                SetNdiMasterEnabled(quickEnableItem.IsChecked);
                RefreshUi();
            };

            ndiMenu.SubmenuOpened += (_, _) => RefreshUi();
            RefreshUi();

            ndiMenu.Items.Add(openControlCenterItem);
            ndiMenu.Items.Add(CreateNdiMenuSeparator());
            ndiMenu.Items.Add(quickEnableItem);
            ndiMenu.Items.Add(runtimeStatusItem);
            return ndiMenu;
        }

        private void ShowNdiControlCenterDialog()
        {
            if (_configManager == null)
            {
                return;
            }

            if (!TryRequirePremiumFeature(Services.Licensing.PremiumFeature.Ndi))
            {
                return;
            }

            var ndiAudioService = _mainWindowServices.GetRequired<INdiAudioCaptureService>();
            var dialog = new NdiControlCenterWindow(
                loadState: () =>
                {
                    string audioMode = _configManager?.ProjectionNdiAudioSourceMode ?? "system";
                    var audioDevices = BuildNdiAudioDeviceOptions(ndiAudioService, audioMode);
                    return new NdiControlCenterWindow.State
                    {
                        MasterEnabled = _configManager?.ProjectionNdiEnabled == true,
                        AutoStartEnabled = _configManager?.ProjectionNdiAutoStartEnabled == true,
                        ProjectionEnabled = _ndiRouter?.IsChannelEnabled(Services.Ndi.NdiChannel.Slide) == true,
                        TransparentEnabled = _ndiRouter?.IsChannelEnabled(Services.Ndi.NdiChannel.Transparent) == true,
                        CaptionEnabled = _ndiRouter?.IsChannelEnabled(Services.Ndi.NdiChannel.Caption) == true,
                        WatermarkEnabled = _ndiRouter?.IsChannelEnabled(Services.Ndi.NdiChannel.Watermark) == true,
                        ConnectionCount = GetTotalNdiConnectionCount(),
                        WatermarkText = _configManager?.ProjectionNdiIdleFrameWatermarkText ?? string.Empty,
                        WatermarkPosition = _configManager?.ProjectionNdiIdleFrameWatermarkPosition,
                        WatermarkFontFamily = _configManager?.ProjectionNdiIdleFrameWatermarkFontFamily,
                        WatermarkFontSize = _configManager?.ProjectionNdiIdleFrameWatermarkFontSize ?? 48,
                        WatermarkOpacity = _configManager?.ProjectionNdiIdleFrameWatermarkOpacity ?? 43,
                        AudioEnabled = _configManager?.ProjectionNdiAudioEnabled == true,
                        AudioSourceMode = audioMode,
                        AudioDevices = audioDevices,
                        AudioDeviceId = ResolveNdiAudioSelectedDeviceId(audioDevices, _configManager, audioMode),
                        AudioDeviceName = ResolveNdiAudioSelectedDeviceName(audioDevices, _configManager, audioMode, ndiAudioService),
                        AudioStatusText = BuildNdiAudioStatusText(ndiAudioService, _configManager)
                    };
                },
                setMaster: enabled => SetNdiMasterEnabled(enabled),
                setAutoStart: enabled =>
                {
                    if (_configManager == null)
                    {
                        return;
                    }

                    _configManager.ProjectionNdiAutoStartEnabled = enabled;
                    ShowStatus(enabled ? "NDI自动启动已开启" : "NDI自动启动已关闭");
                },
                setProjection: enabled =>
                {
                    _ndiRouter?.SetChannelEnabled(Services.Ndi.NdiChannel.Slide, enabled);
                    if (enabled && _configManager?.ProjectionNdiEnabled == true)
                    {
                        _ndiTransportCoordinator?.PushTransparentIdleFrame(NdiChannel.Slide);
                    }
                    ApplyNdiAudioConfiguration();
                    ShowStatus(enabled ? "投影通道已开启" : "投影通道已关闭");
                },
                setCaption: enabled =>
                {
                    SetLiveCaptionNdiEnabled(enabled);
                },
                setTransparent: enabled =>
                {
                    _ndiRouter?.SetChannelEnabled(Services.Ndi.NdiChannel.Transparent, enabled);
                    if (enabled && _configManager?.ProjectionNdiEnabled == true)
                    {
                        _ndiTransportCoordinator?.PushTransparentIdleFrame(NdiChannel.Transparent);
                    }
                    ShowStatus(enabled ? "透明通道已开启" : "透明通道已关闭");
                },
                setWatermark: enabled =>
                {
                    _ndiRouter?.SetChannelEnabled(Services.Ndi.NdiChannel.Watermark, enabled);
                    if (enabled && _configManager?.ProjectionNdiEnabled == true)
                    {
                        _ndiTransportCoordinator?.PushTransparentIdleFrame(NdiChannel.Watermark);
                    }
                    ShowStatus(enabled ? "水印通道已开启" : "水印通道已关闭");
                },
                setWatermarkText: text =>
                {
                    if (_configManager == null)
                    {
                        return;
                    }
                    _configManager.ProjectionNdiIdleFrameWatermarkText = text ?? string.Empty;
                },
                setWatermarkPosition: position =>
                {
                    if (_configManager == null)
                    {
                        return;
                    }
                    _configManager.ProjectionNdiIdleFrameWatermarkPosition = position;
                },
                setWatermarkFontFamily: fontFamily =>
                {
                    if (_configManager == null)
                    {
                        return;
                    }
                    _configManager.ProjectionNdiIdleFrameWatermarkFontFamily = string.IsNullOrWhiteSpace(fontFamily) ? "Microsoft YaHei UI" : fontFamily;
                },
                setWatermarkFontSize: fontSize =>
                {
                    if (_configManager == null)
                    {
                        return;
                    }
                    _configManager.ProjectionNdiIdleFrameWatermarkFontSize = Math.Clamp(fontSize, 10, 220);
                },
                setWatermarkOpacity: opacity =>
                {
                    if (_configManager == null)
                    {
                        return;
                    }
                    _configManager.ProjectionNdiIdleFrameWatermarkOpacity = Math.Clamp(opacity, 0, 100);
                },
                setAudioEnabled: enabled =>
                {
                    if (_configManager == null)
                    {
                        return;
                    }
                    _configManager.ProjectionNdiAudioEnabled = enabled;
                    ShowStatus(enabled ? "NDI音频已开启" : "NDI音频已关闭");
                },
                setAudioSourceMode: mode =>
                {
                    if (_configManager == null)
                    {
                        return;
                    }
                    _configManager.ProjectionNdiAudioSourceMode = mode;
                    if (string.Equals(mode, "none", StringComparison.OrdinalIgnoreCase))
                    {
                        _configManager.ProjectionNdiAudioEnabled = false;
                    }
                },
                setAudioInputDeviceId: deviceId =>
                {
                    if (_configManager == null)
                    {
                        return;
                    }
                    _configManager.ProjectionNdiAudioInputDeviceId = deviceId ?? string.Empty;
                },
                setAudioSystemDeviceId: deviceId =>
                {
                    if (_configManager == null)
                    {
                        return;
                    }
                    _configManager.ProjectionNdiAudioSystemDeviceId = deviceId ?? string.Empty;
                },
                applyAudioConfiguration: () => ApplyNdiAudioConfiguration(),
                pushWatermarkFrame: () =>
                {
                    if (_configManager?.ProjectionNdiEnabled != true)
                    {
                        return;
                    }
                    _ndiTransportCoordinator?.PushTransparentIdleFrame(NdiChannel.Watermark);
                })
            {
                Owner = this
            };
            dialog.ShowDialog();
        }

        private static IReadOnlyList<NdiControlCenterWindow.AudioDeviceOption> BuildNdiAudioDeviceOptions(
            INdiAudioCaptureService audioService,
            string mode)
        {
            if (audioService == null)
            {
                return Array.Empty<NdiControlCenterWindow.AudioDeviceOption>();
            }

            NdiAudioSourceMode sourceMode = ParseNdiAudioSourceMode(mode);
            if (sourceMode == NdiAudioSourceMode.None)
            {
                return Array.Empty<NdiControlCenterWindow.AudioDeviceOption>();
            }

            return audioService.EnumerateDevices(sourceMode)
                .Select(device => new NdiControlCenterWindow.AudioDeviceOption
                {
                    Id = device.Id,
                    Name = device.IsDefault ? $"{device.Name}（默认）" : device.Name,
                    IsDefault = device.IsDefault
                })
                .ToArray();
        }

        private static string ResolveNdiAudioSelectedDeviceId(
            IReadOnlyList<NdiControlCenterWindow.AudioDeviceOption> devices,
            ConfigManager config,
            string mode)
        {
            string configured = string.Equals(mode, "input", StringComparison.OrdinalIgnoreCase)
                ? config?.ProjectionNdiAudioInputDeviceId
                : config?.ProjectionNdiAudioSystemDeviceId;

            if (!string.IsNullOrWhiteSpace(configured))
            {
                return configured;
            }

            return devices?.FirstOrDefault(device => device.IsDefault)?.Id
                   ?? devices?.FirstOrDefault()?.Id
                   ?? string.Empty;
        }

        private static string ResolveNdiAudioSelectedDeviceName(
            IReadOnlyList<NdiControlCenterWindow.AudioDeviceOption> devices,
            ConfigManager config,
            string mode,
            INdiAudioCaptureService audioService)
        {
            if (audioService?.IsRunning == true && !string.IsNullOrWhiteSpace(audioService.CurrentDeviceName))
            {
                return audioService.CurrentDeviceName;
            }

            string selectedId = ResolveNdiAudioSelectedDeviceId(devices, config, mode);
            return devices?.FirstOrDefault(device => string.Equals(device.Id, selectedId, StringComparison.OrdinalIgnoreCase))?.Name
                   ?? string.Empty;
        }

        private static string BuildNdiAudioStatusText(INdiAudioCaptureService audioService, ConfigManager config)
        {
            if (audioService == null)
            {
                return "音频服务未初始化。";
            }

            if (config?.ProjectionNdiAudioEnabled != true)
            {
                return "声音已关闭。";
            }

            if (!string.IsNullOrWhiteSpace(audioService.LastError))
            {
                return audioService.LastError;
            }

            return audioService.IsRunning
                ? $"正在传输：{audioService.CurrentDeviceName}"
                : "启用总开关和音频后开始传输声音。";
        }

        private static NdiAudioSourceMode ParseNdiAudioSourceMode(string mode)
        {
            return mode?.Trim().ToLowerInvariant() switch
            {
                "input" => NdiAudioSourceMode.Input,
                "system" => NdiAudioSourceMode.System,
                _ => NdiAudioSourceMode.None
            };
        }

        private void UpdateNdiRuntimeStatusItem(MenuItem statusItem)
        {
            if (_configManager == null || statusItem == null)
            {
                return;
            }

            int connectionCount = GetTotalNdiConnectionCount();
            bool connected = _configManager.ProjectionNdiEnabled && connectionCount > 0;
            statusItem.Header = connected ? $"已连接（{connectionCount}）" : "未连接";
            statusItem.Foreground = connected ? WpfBrushes.LimeGreen : WpfBrushes.Gray;
        }

        private void SetNdiMasterEnabled(bool enabled)
        {
            if (_configManager == null)
            {
                return;
            }

            if (enabled && !TryRequirePremiumFeature(Services.Licensing.PremiumFeature.Ndi))
            {
                _configManager.ProjectionNdiEnabled = false;
                ApplyNdiAudioConfiguration();
                return;
            }

            _configManager.ProjectionNdiEnabled = enabled;
            if (!enabled)
            {
                SetLiveCaptionNdiEnabled(false);
                ApplyNdiAudioConfiguration();
                _ndiTransportCoordinator?.StopAll();
                StopVideoNdiTimer();
                StopNdiDiscoveryTimer();
                ShowStatus("NDI输出已关闭");
                return;
            }

            if (_videoPlayerManager?.IsPlaying == true)
            {
                StartVideoNdiTimer();
            }

            bool runtimeReady = ProjectionNdiRuntimeProbe.IsRuntimeAvailable();
            if (!runtimeReady)
            {
                bool started = TryLaunchNdiRuntimeInstaller();
                if (started)
                {
                    ShowStatus("NDI未连接，已打开安装程序");
                }
                else
                {
                    bool openedOfficial = PromptAndOpenNdiOfficialDownloadPage();
                    ShowStatus(openedOfficial
                        ? "NDI未连接，已打开官方下载页"
                        : "NDI未连接，请先安装 NDI Runtime");
                }
                return;
            }

            PushWatermarkIdleFramesForEnabledChannels();
            _ndiTransportCoordinator?.PushTransparentIdleFrame(NdiChannel.Watermark);
            ApplyNdiAudioConfiguration();
            StartNdiDiscoveryTimer(resetWindow: true);
            ShowStatus("NDI已开启，等待客户端连接");
        }

        private void ApplyNdiAutoStartIfNeeded()
        {
            if (_configManager?.ProjectionNdiAutoStartEnabled != true)
            {
                return;
            }

            if (_configManager.ProjectionNdiEnabled)
            {
                return;
            }

            if (TryRequirePremiumFeature(Services.Licensing.PremiumFeature.Ndi))
            {
                SetNdiMasterEnabled(true);
            }
        }

        private void ApplyNdiAudioConfiguration()
        {
            try
            {
                _mainWindowServices?.GetRequired<INdiAudioCaptureService>()?.ApplyConfiguration();
            }
            catch
            {
            }
        }

        private static Separator CreateNdiMenuSeparator()
        {
            var separator = new Separator
            {
                Margin = new Thickness(10, 6, 10, 6)
            };

            var lineBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(210, 216, 226));
            var template = new ControlTemplate(typeof(Separator));
            var border = new FrameworkElementFactory(typeof(Border));
            border.SetValue(Border.HeightProperty, 1.0);
            border.SetValue(Border.BackgroundProperty, lineBrush);
            border.SetValue(Border.SnapsToDevicePixelsProperty, true);
            template.VisualTree = border;
            separator.Template = template;
            return separator;
        }
        private static bool TryLaunchNdiRuntimeInstaller()
        {
            try
            {
                string appBase = AppDomain.CurrentDomain.BaseDirectory;
                string[] candidates =
                {
                    Path.Combine(appBase, "data", "NDI6Runtime.exe"),
                    Path.Combine(AppContext.BaseDirectory, "data", "NDI6Runtime.exe"),
                    Path.Combine(Environment.CurrentDirectory, "data", "NDI6Runtime.exe")
                };

                foreach (string path in candidates)
                {
                    if (!File.Exists(path))
                    {
                        continue;
                    }

                    var psi = new ProcessStartInfo
                    {
                        FileName = path,
                        UseShellExecute = true,
                        Verb = "runas"
                    };
                    Process.Start(psi);
                    return true;
                }

                return false;
            }
            catch
            {
                return false;
            }
        }

        private static bool PromptAndOpenNdiOfficialDownloadPage()
        {
            try
            {
                var result = System.Windows.MessageBox.Show(
                    "未检测到本地 NDI Runtime 安装包，是否打开 NDI 官方下载页面？",
                    "NDI Runtime 未检测到",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Information);

                if (result != MessageBoxResult.Yes)
                {
                    return false;
                }

                Process.Start(new ProcessStartInfo
                {
                    FileName = NdiOfficialDownloadUrl,
                    UseShellExecute = true
                });

                return true;
            }
            catch
            {
                return false;
            }
        }

        private void StartNdiDiscoveryTimer(bool resetWindow = false)
        {
            if (_ndiDiscoveryTimer == null)
            {
                _ndiDiscoveryTimer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background)
                {
                    Interval = NdiDiscoveryInterval
                };
                _ndiDiscoveryTimer.Tick += (_, _) => TryPublishNdiDiscoveryHeartbeat();
            }

            if (resetWindow || _ndiDiscoveryStartedAtUtc == DateTime.MinValue)
            {
                _ndiDiscoveryStartedAtUtc = DateTime.UtcNow;
            }

            if (!_ndiDiscoveryTimer.IsEnabled)
            {
                _ndiDiscoveryTimer.Start();
            }
        }

        private void StopNdiDiscoveryTimer()
        {
            if (_ndiDiscoveryTimer != null && _ndiDiscoveryTimer.IsEnabled)
            {
                _ndiDiscoveryTimer.Stop();
            }

            _ndiDiscoveryStartedAtUtc = DateTime.MinValue;
        }

        private void TryPublishNdiDiscoveryHeartbeat()
        {
            try
            {
                if (!(_configManager?.ProjectionNdiEnabled ?? false))
                {
                    StopNdiDiscoveryTimer();
                    return;
                }

                int connectionCount = GetTotalNdiConnectionCount();

                bool discoveryExpired = _ndiDiscoveryStartedAtUtc != DateTime.MinValue
                    && (DateTime.UtcNow - _ndiDiscoveryStartedAtUtc) >= NdiDiscoveryDuration;
                if (discoveryExpired && connectionCount <= 0)
                {
                    _configManager.ProjectionNdiEnabled = false;
                    SetLiveCaptionNdiEnabled(false);
                    _ndiTransportCoordinator?.StopAll();
                    StopVideoNdiTimer();
                    StopNdiDiscoveryTimer();
                    ShowStatus("2分钟内无客户端连接，NDI输出已自动关闭");
                    return;
                }

                // 主开关开启后持续发送空闲水印心跳（未投影时），
                // 让圣经/图片等未进入物理投影时也能在 NDI 侧保持可见。
                if (_projectionManager?.IsProjectionActive != true)
                {
                    PushWatermarkIdleFramesForEnabledChannels();
                }
            }
            catch
            {
            }
        }

        private int GetTotalNdiConnectionCount()
        {
            if (_ndiTransportCoordinator == null)
            {
                return 0;
            }

            int total = 0;
            total += _ndiTransportCoordinator.GetConnectionCount(NdiChannel.Slide);
            total += _ndiTransportCoordinator.GetConnectionCount(NdiChannel.Caption);
            total += _ndiTransportCoordinator.GetConnectionCount(NdiChannel.Video);
            total += _ndiTransportCoordinator.GetConnectionCount(NdiChannel.Watermark);
            total += _ndiTransportCoordinator.GetConnectionCount(NdiChannel.Transparent);
            return total;
        }

        private void PushWatermarkIdleFramesForEnabledChannels()
        {
            if (_ndiTransportCoordinator == null || _ndiRouter == null)
            {
                return;
            }

            foreach (NdiChannel channel in NdiIdleFrameChannelSelector.SelectChannels(
                         slideEnabled: _ndiRouter.IsChannelEnabled(NdiChannel.Slide),
                         transparentEnabled: _ndiRouter.IsChannelEnabled(NdiChannel.Transparent),
                         // 字幕首帧、清屏和刷新由字幕输出队列负责，通用心跳不能覆盖正在显示的字幕。
                         captionEnabled: false,
                         videoEnabled: _ndiRouter.IsChannelEnabled(NdiChannel.Video),
                         watermarkEnabled: _ndiRouter.IsChannelEnabled(NdiChannel.Watermark)))
            {
                _ndiTransportCoordinator.PushTransparentIdleFrame(channel);
            }

            ShowStatus("NDI已刷新");
        }

    }
}




