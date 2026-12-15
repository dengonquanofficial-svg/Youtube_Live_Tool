using System;
using System.Collections.Generic;
using System.IO;
using LiveTool.Core;

namespace LiveTool.Tests
{
    static class SecretAndAclTests
    {
        public static void DPAPI_V3U_V3M_V2_V1_Roundtrip()
        {
            var keyId = Secret.NewKeyId();
            var plain = "live-key-abcd-1234-efgh";

            var encUser = Secret.ProtectFor(plain, keyId, false);
            Assert.True(encUser.StartsWith(Secret.V3User, StringComparison.Ordinal));
            Assert.Equal(plain, Secret.UnprotectFor(encUser, keyId));

            var encMachine = Secret.ProtectFor(plain, keyId, true);
            Assert.True(encMachine.StartsWith(Secret.V3Machine, StringComparison.Ordinal));
            Assert.Equal(plain, Secret.UnprotectFor(encMachine, keyId));

            // Root token v3u / v3m / legacy v1
            var tokU = Secret.Protect("refresh-tok-xyz", false);
            var tokM = Secret.Protect("refresh-tok-xyz", true);
            Assert.True(tokU.StartsWith(Secret.V3User, StringComparison.Ordinal));
            Assert.True(tokM.StartsWith(Secret.V3Machine, StringComparison.Ordinal));
            Assert.Equal("refresh-tok-xyz", Secret.Unprotect(tokU));
            Assert.Equal("refresh-tok-xyz", Secret.Unprotect(tokM));
        }

        public static void MigrateAllSecrets_V3U_V3M_Roundtrip(TestContext ctx)
        {
            var dataDir = Path.Combine(ctx.Root, "migrate_data");
            Directory.CreateDirectory(RootPaths.StreamsDirOf(dataDir));

            var rs = RootSettings.Load(dataDir);
            rs.GoogleClientSecretProtected = Secret.Protect("g-secret-123", false);
            rs.GoogleRefreshTokenProtected = Secret.Protect("g-refresh-456", false);
            rs.Save(dataDir);

            var sp = new StreamPaths(Path.Combine(RootPaths.StreamsDirOf(dataDir), "StreamA"), ctx.AppDir);
            sp.EnsureDirs();
            var cfg = new StreamConfig { Name = "StreamA" };
            cfg.SetStreamKey("yt-key-aaaa-bbbb", false);
            cfg.Save(sp);

            List<string> errs;
            int countToMachine = Secret.MigrateAllSecrets(dataDir, true, out errs);
            Assert.Equal(0, errs.Count);
            Assert.Equal(3, countToMachine);

            var rsM = RootSettings.Load(dataDir);
            Assert.True(rsM.GoogleClientSecretProtected.StartsWith(Secret.V3Machine));
            Assert.True(rsM.GoogleRefreshTokenProtected.StartsWith(Secret.V3Machine));
            Assert.Equal("g-secret-123", Secret.Unprotect(rsM.GoogleClientSecretProtected));
            Assert.Equal("g-refresh-456", Secret.Unprotect(rsM.GoogleRefreshTokenProtected));

            var cfgM = StreamConfig.Load(sp);
            Assert.True(cfgM.StreamKeyProtected.StartsWith(Secret.V3Machine));
            Assert.Equal("yt-key-aaaa-bbbb", cfgM.GetStreamKey());

            int countToUser = Secret.MigrateAllSecrets(dataDir, false, out errs);
            Assert.Equal(0, errs.Count);
            Assert.Equal(3, countToUser);

            var cfgU = StreamConfig.Load(sp);
            Assert.True(cfgU.StreamKeyProtected.StartsWith(Secret.V3User));
            Assert.Equal("yt-key-aaaa-bbbb", cfgU.GetStreamKey());
        }

        public static void LockDataDirForService(TestContext ctx)
        {
            var dir = Path.Combine(ctx.Root, "locked_data");
            Directory.CreateDirectory(Path.Combine(dir, "streams", "S1"));
            var cfgFile = Path.Combine(dir, "streams", "S1", "config.json");
            File.WriteAllText(cfgFile, "{\"Name\":\"S1\"}");

            var owner = AclUtil.CurrentUserSid();
            AclUtil.LockDataDirForService(dir, owner);

            Assert.True(AclUtil.VerifyOnlyAllowedPrincipals(dir, owner), "Directory ACL must allow only Owner, SYSTEM, and Administrators");
            Assert.Equal("{\"Name\":\"S1\"}", File.ReadAllText(cfgFile));
        }

        public static void LockDataDirForService_Strips_Child_Explicit_ACE(TestContext ctx)
        {
            var dir = Path.Combine(ctx.Root, "locked_child_data");
            Directory.CreateDirectory(Path.Combine(dir, "streams", "S1"));
            var cfgFile = Path.Combine(dir, "streams", "S1", "config.json");
            File.WriteAllText(cfgFile, "{\"Name\":\"S1\"}");

            // Add an explicit BuiltinUsers Read ACE on child file WITHOUT setting AreAccessRulesProtected
            var fi = new FileInfo(cfgFile);
            var fsec = fi.GetAccessControl();
            var usersSid = new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.BuiltinUsersSid, null);
            fsec.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(
                usersSid,
                System.Security.AccessControl.FileSystemRights.Read,
                System.Security.AccessControl.AccessControlType.Allow));
            fi.SetAccessControl(fsec);

            var owner = AclUtil.CurrentUserSid();
            AclUtil.LockDataDirForService(dir, owner);

            Assert.True(AclUtil.VerifyOnlyAllowedPrincipals(dir, owner), "Directory ACL must remain locked");
            Assert.True(AclUtil.VerifyFileOnlyAllowedPrincipals(cfgFile, owner), "Child config.json explicit Users ACE must be stripped");
        }
    }
}
