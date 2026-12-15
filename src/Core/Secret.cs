using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace LiveTool.Core
{
    /// <summary>
    /// Mã hoá chuỗi bí mật (stream key, refresh token) bằng Windows DPAPI:
    /// - Chế độ mặc định (v3u:): DataProtectionScope.CurrentUser — user khác trên cùng máy không thể giải mã.
    /// - Chế độ Windows Service (v3m:): DataProtectionScope.LocalMachine kết hợp khoá ACL NTFS trên DataDir.
    /// Vẫn giải mã được dữ liệu cũ v1 / v2 để tự nâng cấp.
    /// </summary>
    public static class Secret
    {
        static readonly byte[] EntropyV1 = Encoding.UTF8.GetBytes("LiveTool.v1.secret");
        static readonly byte[] EntropyV3Root = Encoding.UTF8.GetBytes("LiveTool.v3.secret");

        const string V2 = "v2:";
        public const string V3User = "v3u:";
        public const string V3Machine = "v3m:";

        static DataProtectionScope ScopeOf(bool machineScope)
        {
            return machineScope ? DataProtectionScope.LocalMachine : DataProtectionScope.CurrentUser;
        }

        static byte[] EntropyV2For(string id)
        {
            return Encoding.UTF8.GetBytes("LiveTool.v2.stream:" + (id ?? ""));
        }

        static byte[] EntropyV3For(string id)
        {
            return Encoding.UTF8.GetBytes("LiveTool.v3.stream:" + (id ?? ""));
        }

        public static string NewKeyId()
        {
            var b = new byte[24];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(b);
            return Convert.ToBase64String(b);
        }

        /// <summary>Mã hoá gắn với một luồng (v3u: CurrentUser hoặc v3m: LocalMachine).</summary>
        public static string ProtectFor(string plain, string streamKeyId, bool machineScope = false)
        {
            if (string.IsNullOrEmpty(plain)) return "";
            var data = ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), EntropyV3For(streamKeyId), ScopeOf(machineScope));
            return (machineScope ? V3Machine : V3User) + Convert.ToBase64String(data);
        }

        /// <summary>Giải mã key của luồng (hỗ trợ v3u, v3m, v2, v1). Null nếu không giải mã được.</summary>
        public static string UnprotectFor(string protectedText, string streamKeyId)
        {
            if (string.IsNullOrEmpty(protectedText)) return "";
            try
            {
                if (protectedText.StartsWith(V3User, StringComparison.Ordinal))
                {
                    if (string.IsNullOrEmpty(streamKeyId)) return null;
                    var data = ProtectedData.Unprotect(Convert.FromBase64String(protectedText.Substring(V3User.Length)), EntropyV3For(streamKeyId), DataProtectionScope.CurrentUser);
                    return Encoding.UTF8.GetString(data);
                }
                if (protectedText.StartsWith(V3Machine, StringComparison.Ordinal))
                {
                    if (string.IsNullOrEmpty(streamKeyId)) return null;
                    var data = ProtectedData.Unprotect(Convert.FromBase64String(protectedText.Substring(V3Machine.Length)), EntropyV3For(streamKeyId), DataProtectionScope.LocalMachine);
                    return Encoding.UTF8.GetString(data);
                }
                if (protectedText.StartsWith(V2, StringComparison.Ordinal))
                {
                    if (string.IsNullOrEmpty(streamKeyId)) return null;
                    var data = ProtectedData.Unprotect(Convert.FromBase64String(protectedText.Substring(V2.Length)), EntropyV2For(streamKeyId), DataProtectionScope.LocalMachine);
                    return Encoding.UTF8.GetString(data);
                }
                return Unprotect(protectedText);
            }
            catch
            {
                return null;
            }
        }

        public static bool IsScopeMatch(string protectedText, bool machineScope)
        {
            if (string.IsNullOrEmpty(protectedText)) return true;
            return protectedText.StartsWith(machineScope ? V3Machine : V3User, StringComparison.Ordinal);
        }

        public static string Protect(string plain, bool machineScope = false)
        {
            if (string.IsNullOrEmpty(plain)) return "";
            var data = ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), EntropyV3Root, ScopeOf(machineScope));
            return (machineScope ? V3Machine : V3User) + Convert.ToBase64String(data);
        }

        /// <summary>Giải mã chuỗi bí mật ở settings.json (hỗ trợ v3u, v3m, v1). Trả về null nếu không giải mã được.</summary>
        public static string Unprotect(string protectedText)
        {
            if (string.IsNullOrEmpty(protectedText)) return "";
            try
            {
                if (protectedText.StartsWith(V3User, StringComparison.Ordinal))
                {
                    var data = ProtectedData.Unprotect(Convert.FromBase64String(protectedText.Substring(V3User.Length)), EntropyV3Root, DataProtectionScope.CurrentUser);
                    return Encoding.UTF8.GetString(data);
                }
                if (protectedText.StartsWith(V3Machine, StringComparison.Ordinal))
                {
                    var data = ProtectedData.Unprotect(Convert.FromBase64String(protectedText.Substring(V3Machine.Length)), EntropyV3Root, DataProtectionScope.LocalMachine);
                    return Encoding.UTF8.GetString(data);
                }
                var legacy = ProtectedData.Unprotect(Convert.FromBase64String(protectedText), EntropyV1, DataProtectionScope.LocalMachine);
                return Encoding.UTF8.GetString(legacy);
            }
            catch
            {
                return null;
            }
        }

        /// <summary>Chuyển đổi toàn bộ key/token trong DataDir giữa CurrentUser (v3u:) và LocalMachine (v3m:).</summary>
        public static int MigrateAllSecrets(string dataDir, bool toMachineScope, out List<string> errors)
        {
            errors = new List<string>();
            int migrated = 0;

            try
            {
                var rs = RootSettings.Load(dataDir);
                bool changed = false;
                if (!string.IsNullOrEmpty(rs.GoogleClientSecretProtected) && !IsScopeMatch(rs.GoogleClientSecretProtected, toMachineScope))
                {
                    var plain = Unprotect(rs.GoogleClientSecretProtected);
                    if (plain == null) errors.Add("Không giải mã được Google Client Secret để chuyển đổi.");
                    else { rs.GoogleClientSecretProtected = Protect(plain, toMachineScope); changed = true; migrated++; }
                }
                if (!string.IsNullOrEmpty(rs.GoogleRefreshTokenProtected) && !IsScopeMatch(rs.GoogleRefreshTokenProtected, toMachineScope))
                {
                    var plain = Unprotect(rs.GoogleRefreshTokenProtected);
                    if (plain == null) errors.Add("Không giải mã được Google Refresh Token để chuyển đổi.");
                    else { rs.GoogleRefreshTokenProtected = Protect(plain, toMachineScope); changed = true; migrated++; }
                }
                if (changed) rs.Save(dataDir);
            }
            catch (Exception ex)
            {
                errors.Add("settings.json: " + ex.Message);
            }

            try
            {
                var streamsDir = RootPaths.StreamsDirOf(dataDir);
                if (Directory.Exists(streamsDir))
                {
                    foreach (var dir in Directory.GetDirectories(streamsDir))
                    {
                        if (Path.GetFileName(dir).StartsWith(".")) continue;
                        var sp = new StreamPaths(dir);
                        var cfg = StreamConfig.Load(sp);
                        if (cfg == null) continue;
                        if (!string.IsNullOrEmpty(cfg.StreamKeyProtected) && !IsScopeMatch(cfg.StreamKeyProtected, toMachineScope))
                        {
                            if (cfg.MigrateStreamKey(toMachineScope))
                            {
                                cfg.Save(sp);
                                migrated++;
                            }
                            else
                            {
                                errors.Add("Không giải mã được stream key của luồng \"" + (string.IsNullOrEmpty(cfg.Name) ? sp.Name : cfg.Name) + "\".");
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                errors.Add("streams: " + ex.Message);
            }

            return migrated;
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
