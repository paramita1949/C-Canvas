using System;
using System.IO;
using System.Text.Json.Serialization;

namespace ImageColorChanger.Services.Membership
{
    public sealed class MembershipOffer
    {
        [JsonPropertyName("schema_version")] public int SchemaVersion { get; set; }
        [JsonPropertyName("revision")] public string Revision { get; set; }
        [JsonPropertyName("enabled")] public bool Enabled { get; set; }
        [JsonPropertyName("title")] public string Title { get; set; }
        [JsonPropertyName("html")] public string Html { get; set; }
        [JsonPropertyName("fallback_text")] public string FallbackText { get; set; }

        internal void Validate()
        {
            if (SchemaVersion != 1 || string.IsNullOrWhiteSpace(Revision) || Revision.Length > 128 ||
                string.IsNullOrWhiteSpace(Title) || Title.Length > 80 || Html == null || Html.Length > 48000 ||
                FallbackText == null || FallbackText.Length > 4000 || Enabled && string.IsNullOrWhiteSpace(Html))
                throw new InvalidDataException("会员页面内容有误，请刷新重试");
        }
    }
}
