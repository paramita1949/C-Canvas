using System.Text.Json;
using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace ImageColorChanger.Services.RemoteConfiguration
{
    internal interface IRemoteConfigurationHandler
    {
        string ModuleKey { get; }
        Task ApplyAsync(JsonElement configuration, CancellationToken cancellationToken);
    }

    // 每次请求独立的加密协商上下文；通道不持有业务模块密钥。
    internal interface IRemoteConfigurationExchange : IDisposable
    {
        void PrepareRequest(HttpRequestMessage request);
        Task ApplyAsync(JsonElement configuration, CancellationToken cancellationToken);
    }
    internal interface IRemoteConfigurationExchangeHandler : IRemoteConfigurationHandler
    {
        IRemoteConfigurationExchange CreateExchange();
    }
}
