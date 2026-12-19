using System;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ImageColorChanger.Services.OnlineScores;

namespace ImageColorChanger.Services.RemoteConfiguration
{
    // 每个请求独立协商；成功响应必须是密文，不能降级接收明文业务配置。
    internal sealed class ClientDeliveryExchange : IDisposable
    {
        private readonly string _purpose;
        private readonly ECDiffieHellman _key = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        internal ClientDeliveryExchange(string purpose) { _purpose = purpose; }
        internal void Prepare(HttpRequestMessage request) => request.Headers.Add("X-Canvas-Delivery-Key",
            Convert.ToBase64String(_key.ExportSubjectPublicKeyInfo()));

        internal JsonDocument Decode(JsonElement envelope)
        {
            try
            {
                if (envelope.GetProperty("version").GetInt32() != 1 || envelope.GetProperty("cipher").GetString() != "ECDH-P256+A256GCM")
                    throw new InvalidDataException("服务器未提供加密下发内容。");
                string payload = envelope.GetProperty("payload").GetString();
                if (payload == null || payload.Length > 262144) throw new InvalidDataException("下发内容超过大小限制。");
                byte[] peerBytes = Convert.FromBase64String(envelope.GetProperty("server_key").GetString());
                if (peerBytes.Length > 160) throw new InvalidDataException("下发协商公钥无效。");
                using var peer = ECDiffieHellman.Create();
                peer.ImportSubjectPublicKeyInfo(peerBytes, out int consumed);
                if (peer.KeySize != 256 || consumed != peerBytes.Length) throw new InvalidDataException("下发协商公钥无效。");
                byte[] key = _key.DeriveKeyFromHash(peer.PublicKey, HashAlgorithmName.SHA256);
                byte[] cipher = Convert.FromBase64String(payload), clear = new byte[cipher.Length];
                try
                {
                    using var aes = new AesGcm(key, 16);
                    aes.Decrypt(Convert.FromBase64String(envelope.GetProperty("nonce").GetString()), cipher,
                        Convert.FromBase64String(envelope.GetProperty("tag").GetString()), clear,
                        Encoding.UTF8.GetBytes("canvas_delivery:v1:" + _purpose));
                    using var signed = JsonDocument.Parse(clear, new JsonDocumentOptions { MaxDepth = 24 });
                    byte[] bytes = Convert.FromBase64String(signed.RootElement.GetProperty("payload").GetString());
                    byte[] signature = Convert.FromBase64String(signed.RootElement.GetProperty("signature").GetString());
                    if (bytes.Length > 65536) throw new InvalidDataException("下发正文超过大小限制。");
                    using var verifier = ECDsa.Create();
                    verifier.ImportSubjectPublicKeyInfo(Convert.FromBase64String(OnlineScoreRouteConfiguration.PublicKey), out _);
                    if (signature.Length != 64 || !verifier.VerifyData(bytes, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
                        throw new InvalidDataException("下发签名校验失败。");
                    using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 24 });
                    var root = document.RootElement;
                    var now = DateTimeOffset.UtcNow;
                    var issued = DateTimeOffset.FromUnixTimeSeconds(root.GetProperty("issued_at").GetInt64());
                    var expires = DateTimeOffset.FromUnixTimeSeconds(root.GetProperty("expires_at").GetInt64());
                    if (root.GetProperty("version").GetInt32() != 1 || root.GetProperty("purpose").GetString() != _purpose ||
                        issued > now.AddMinutes(5) || expires <= now || expires <= issued || expires > issued.AddMinutes(15))
                        throw new InvalidDataException("下发用途或有效期校验失败。");
                    return JsonDocument.Parse(root.GetProperty("data").GetRawText(), new JsonDocumentOptions { MaxDepth = 24 });
                }
                finally { CryptographicOperations.ZeroMemory(key); CryptographicOperations.ZeroMemory(clear); }
            }
            catch (Exception ex) when (ex is CryptographicException || ex is JsonException || ex is ArgumentException ||
                ex is FormatException || ex is InvalidOperationException || ex is System.Collections.Generic.KeyNotFoundException)
            { throw new InvalidDataException("加密下发验证失败。", ex); }
        }

        internal async Task DecodeResponseAsync(HttpResponseMessage response, CancellationToken ct = default)
        {
            string text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var document = JsonDocument.Parse(text);
            if (!response.IsSuccessStatusCode && !document.RootElement.TryGetProperty("cipher", out _)) return;
            using var clear = Decode(document.RootElement);
            var original = response.Content;
            response.Content = new StringContent(clear.RootElement.GetRawText(), Encoding.UTF8, "application/json");
            original.Dispose();
        }
        public void Dispose() => _key.Dispose();
    }
}
