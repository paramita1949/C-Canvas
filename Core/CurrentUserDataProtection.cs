using System;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace ImageColorChanger.Core
{
    /// <summary>读取旧 DPAPI 记录；无效数据返回失败，不产生可预期的密码学异常。</summary>
    internal static class CurrentUserDataProtection
    {
        internal static unsafe bool TryUnprotect(byte[] encrypted, byte[] entropy, out byte[] clear, out int error)
        {
            clear = null;
            error = 13; // ERROR_INVALID_DATA
            if (encrypted == null || encrypted.Length == 0) return false;
            fixed (byte* inputPointer = encrypted)
            fixed (byte* entropyPointer = entropy)
            {
                var input = new DataBlob { Length = encrypted.Length, Data = (IntPtr)inputPointer };
                var optionalEntropy = new DataBlob { Length = entropy?.Length ?? 0, Data = (IntPtr)entropyPointer };
                DataBlob output = default;
                try
                {
                    if (!CryptUnprotectData(ref input, IntPtr.Zero, ref optionalEntropy, IntPtr.Zero, IntPtr.Zero, 1, out output))
                    {
                        error = Marshal.GetLastWin32Error();
                        return false;
                    }
                    clear = new byte[output.Length];
                    if (output.Length > 0) Marshal.Copy(output.Data, clear, 0, output.Length);
                    error = 0;
                    return true;
                }
                finally
                {
                    if (output.Data != IntPtr.Zero)
                    {
                        if (output.Length > 0) CryptographicOperations.ZeroMemory(new Span<byte>((void*)output.Data, output.Length));
                        LocalFree(output.Data);
                    }
                }
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DataBlob
        {
            public int Length;
            public IntPtr Data;
        }

        [DllImport("crypt32.dll", ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CryptUnprotectData(ref DataBlob input, IntPtr description, ref DataBlob entropy,
            IntPtr reserved, IntPtr prompt, uint flags, out DataBlob output);

        [DllImport("kernel32.dll", ExactSpelling = true)]
        private static extern IntPtr LocalFree(IntPtr memory);
    }
}
