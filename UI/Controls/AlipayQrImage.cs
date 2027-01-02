using System;
using System.IO;
using System.Windows.Media.Imaging;
using QRCoder;

namespace ImageColorChanger.UI.Controls
{
    internal static class AlipayQrImage
    {
        // Encode the server-issued public authorization URL only. Client secret never enters the QR.
        internal static BitmapSource Create(Uri authorizationUrl)
        {
            if (authorizationUrl == null) throw new ArgumentNullException(nameof(authorizationUrl));
            Services.AuthService.ValidateAlipayAuthorizationUrl(authorizationUrl.AbsoluteUri);
            return Encode(authorizationUrl);
        }
        private static BitmapSource Encode(Uri authorizationUrl)
        {
            using var generator = new QRCodeGenerator();
            using var data = generator.CreateQrCode(authorizationUrl.AbsoluteUri, QRCodeGenerator.ECCLevel.M);
            using var code = new PngByteQRCode(data);
            using var stream = new MemoryStream(code.GetGraphic(6));
            var bitmap = new BitmapImage();
            bitmap.BeginInit(); bitmap.CacheOption = BitmapCacheOption.OnLoad; bitmap.StreamSource = stream;
            bitmap.EndInit(); bitmap.Freeze(); return bitmap;
        }
    }
}
