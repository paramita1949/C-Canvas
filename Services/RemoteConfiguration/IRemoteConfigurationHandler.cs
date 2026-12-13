using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ImageColorChanger.Services.RemoteConfiguration
{
    internal interface IRemoteConfigurationHandler
    {
        string ModuleKey { get; }
        Task ApplyAsync(JsonElement configuration, CancellationToken cancellationToken);
    }
}
