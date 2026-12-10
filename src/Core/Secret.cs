using System;
using System.Security.Cryptography;
using System.Text;

namespace LiveTool.Core
{
    /// <summary>
    /// Mã hoá chuỗi bí mật (stream key, refresh token) bằng Windows DPAPI theo phạm vi máy.
    /// Copy thư mục sang máy khác sẽ không giải mã được, khi đó người dùng phải nhập lại.
    /// </summary>
    public static class Secret
    {
        static readonly byte[] Entropy = Encoding.UTF8.GetBytes("LiveTool.v1.secret");

        public static string Protect(string plain)
        {
            if (string.IsNullOrEmpty(plain)) return "";
            var data = ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), Entropy, DataProtectionScope.LocalMachine);
            return Convert.ToBase64String(data);
        }

        /// <summary>Trả về null nếu không giải mã được (ví dụ copy từ máy khác).</summary>
        public static string Unprotect(string protectedBase64)
        {
            if (string.IsNullOrEmpty(protectedBase64)) return "";
            try
            {
                var data = ProtectedData.Unprotect(Convert.FromBase64String(protectedBase64), Entropy, DataProtectionScope.LocalMachine);
                return Encoding.UTF8.GetString(data);
            }
            catch
            {
                return null;
            }
        }

        /// <summary>Che key khi hiển thị/ghi log: "abcd-****-****-wxyz".</summary>
        public static string Mask(string key)
        {
            if (string.IsNullOrEmpty(key)) return "";
            if (key.Length <= 8) return new string('*', key.Length);
            return key.Substring(0, 4) + new string('*', Math.Max(4, key.Length - 8)) + key.Substring(key.Length - 4);
        }
    }
}
