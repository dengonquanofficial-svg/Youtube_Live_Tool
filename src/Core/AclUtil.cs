using System;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;

namespace LiveTool.Core
{
    /// <summary>
    /// Quản lý quyền NTFS cho chế độ Windows Service (SYSTEM):
    /// khoá thư mục dữ liệu chỉ cho User sở hữu + SYSTEM + Administrators,
    /// và cấp quyền đọc/chạy cho SYSTEM trên thư mục chương trình.
    /// </summary>
    public static class AclUtil
    {
        static readonly SecurityIdentifier SystemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        static readonly SecurityIdentifier AdminsSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);

        public static SecurityIdentifier CurrentUserSid()
        {
            using (var id = WindowsIdentity.GetCurrent())
                return id.User;
        }

        /// <summary>Khoá ACL thư mục dữ liệu (streams, settings, logs) chỉ cho ownerSid + SYSTEM + Administrators.</summary>
        public static void LockDataDirForService(string dataDir, SecurityIdentifier ownerSid)
        {
            if (string.IsNullOrWhiteSpace(dataDir)) throw new ArgumentException("DataDir trống.");
            if (ownerSid == null) ownerSid = CurrentUserSid();

            var full = Path.GetFullPath(dataDir);
            if (!full.StartsWith("\\\\", StringComparison.Ordinal))
            {
                var root = Path.GetPathRoot(full);
                var diDrive = new DriveInfo(root);
                if (!string.Equals(diDrive.DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Ổ đĩa " + root + " (" + diDrive.DriveFormat + ") không phải NTFS nên không thể khoá quyền bảo mật cho Windows Service.");
            }

            Directory.CreateDirectory(full);

            ApplyProtectedDirectoryAcl(new DirectoryInfo(full), ownerSid);

            // Áp lại trên mọi thư mục con và file con, xoá sạch cả Explicit ACE cũ (dù chưa Protect).
            foreach (var sub in Directory.GetDirectories(full, "*", SearchOption.AllDirectories))
            {
                try { ResetInheritance(new DirectoryInfo(sub)); } catch { }
            }
            foreach (var file in Directory.GetFiles(full, "*", SearchOption.AllDirectories))
            {
                try { ResetInheritance(new FileInfo(file)); } catch { }
            }
        }

        static void ApplyProtectedDirectoryAcl(DirectoryInfo di, SecurityIdentifier ownerSid)
        {
            var sec = di.GetAccessControl(AccessControlSections.Access);
            sec.SetAccessRuleProtection(true, false);
            foreach (FileSystemAccessRule rule in sec.GetAccessRules(true, false, typeof(SecurityIdentifier)))
                sec.RemoveAccessRuleSpecific(rule);

            const InheritanceFlags inh = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
            sec.AddAccessRule(new FileSystemAccessRule(ownerSid, FileSystemRights.FullControl, inh, PropagationFlags.None, AccessControlType.Allow));
            sec.AddAccessRule(new FileSystemAccessRule(SystemSid, FileSystemRights.FullControl, inh, PropagationFlags.None, AccessControlType.Allow));
            sec.AddAccessRule(new FileSystemAccessRule(AdminsSid, FileSystemRights.FullControl, inh, PropagationFlags.None, AccessControlType.Allow));
            di.SetAccessControl(sec);
        }

        static void ResetInheritance(DirectoryInfo di)
        {
            var sec = di.GetAccessControl(AccessControlSections.Access);
            var explicitRules = sec.GetAccessRules(true, false, typeof(SecurityIdentifier));
            if (!sec.AreAccessRulesProtected && explicitRules.Count == 0) return;
            sec.SetAccessRuleProtection(false, false);
            foreach (FileSystemAccessRule rule in explicitRules)
                sec.RemoveAccessRuleSpecific(rule);
            di.SetAccessControl(sec);
        }

        static void ResetInheritance(FileInfo fi)
        {
            var sec = fi.GetAccessControl(AccessControlSections.Access);
            var explicitRules = sec.GetAccessRules(true, false, typeof(SecurityIdentifier));
            if (!sec.AreAccessRulesProtected && explicitRules.Count == 0) return;
            sec.SetAccessRuleProtection(false, false);
            foreach (FileSystemAccessRule rule in explicitRules)
                sec.RemoveAccessRuleSpecific(rule);
            fi.SetAccessControl(sec);
        }

        /// <summary>Cấp quyền ReadAndExecute cho SYSTEM trên app\ để Windows Service chạy được từ %LocalAppData%.</summary>
        public static void GrantSystemReadExecute(string appDir)
        {
            if (string.IsNullOrWhiteSpace(appDir) || !Directory.Exists(appDir)) return;
            var di = new DirectoryInfo(appDir);
            var sec = di.GetAccessControl(AccessControlSections.Access);
            sec.AddAccessRule(new FileSystemAccessRule(
                SystemSid,
                FileSystemRights.ReadAndExecute,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
            di.SetAccessControl(sec);
        }

        static bool VerifyAllowedRules(AuthorizationRuleCollection rules, SecurityIdentifier ownerSid)
        {
            bool hasOwner = false, hasSys = false, hasAdm = false;
            foreach (FileSystemAccessRule rule in rules)
            {
                var sid = rule.IdentityReference as SecurityIdentifier;
                if (sid == null) return false;
                if (sid.Equals(ownerSid)) { hasOwner = true; continue; }
                if (sid.Equals(SystemSid)) { hasSys = true; continue; }
                if (sid.Equals(AdminsSid)) { hasAdm = true; continue; }
                return false;
            }
            return hasOwner && hasSys && hasAdm;
        }

        /// <summary>Kiểm tra thư mục chỉ cho phép đúng 3 chủ thể: ownerSid, SYSTEM, Administrators.</summary>
        public static bool VerifyOnlyAllowedPrincipals(string dir, SecurityIdentifier ownerSid)
        {
            var di = new DirectoryInfo(dir);
            var sec = di.GetAccessControl(AccessControlSections.Access);
            if (!sec.AreAccessRulesProtected) return false;
            return VerifyAllowedRules(sec.GetAccessRules(true, true, typeof(SecurityIdentifier)), ownerSid);
        }

        /// <summary>Kiểm tra file con chỉ cho phép đúng 3 chủ thể: ownerSid, SYSTEM, Administrators.</summary>
        public static bool VerifyFileOnlyAllowedPrincipals(string filePath, SecurityIdentifier ownerSid)
        {
            var fi = new FileInfo(filePath);
            var sec = fi.GetAccessControl(AccessControlSections.Access);
            return VerifyAllowedRules(sec.GetAccessRules(true, true, typeof(SecurityIdentifier)), ownerSid);
        }
    }
}
