using System;
using System.Collections.Generic;
using System.Net;
using System.Text.Json.Serialization;

namespace ImageColorChanger.Services
{
    public sealed class ClientNoticeContent
    {
        [JsonPropertyName("schema_version")] public int SchemaVersion { get; set; } = 2;
        public string Template { get; set; } = "text";
        public string Audience { get; set; } = "account";
        public string Level { get; set; } = "normal";
        [JsonIgnore] public bool IsUrgent => string.Equals(Level, "urgent", StringComparison.Ordinal);
        [JsonPropertyName("body_format")] public string BodyFormat { get; set; } = "plain";
        [JsonPropertyName("image_url")] public string ImageUrl { get; set; }
        [JsonPropertyName("image_fit")] public string ImageFit { get; set; } = "contain";
        public string Html { get; set; }
        public string Accent { get; set; } = "#874556";
        public string Display { get; set; } = "dialog";
        public string Frequency { get; set; } = "once";
        [JsonPropertyName("defer_projection")] public bool DeferProjection { get; set; } = true;
        [JsonPropertyName("starts_at")] public long? StartsAt { get; set; }
        public int Priority { get; set; }
        public List<ClientNoticeAction> Actions { get; set; } = new();

        public static bool TryHttpsUri(string value, out Uri uri)
        {
            uri = null;
            if (!Uri.TryCreate(value, UriKind.Absolute, out var candidate) || candidate.Scheme != Uri.UriSchemeHttps ||
                candidate.Port != 443 || !string.IsNullOrEmpty(candidate.UserInfo)) return false;
            var host = candidate.DnsSafeHost.ToLowerInvariant();
            if (!host.Contains('.') || IPAddress.TryParse(host, out _) || host.EndsWith(".local") ||
                host.EndsWith(".localhost") || host.EndsWith(".internal") || host.EndsWith(".lan")) return false;
            uri = candidate;
            return true;
        }
    }

    public sealed class ClientNoticeAction
    {
        public string Id { get; set; }
        public string Label { get; set; }
        public string Url { get; set; }
    }

    public sealed class ClientNoticeEventRecord
    {
        public string NoticeKey { get; set; }
        public string EventId { get; set; }
        public string EventType { get; set; }
        public string ActionId { get; set; }
        public string Username { get; set; }
        public string Channel { get; set; }
    }
}
