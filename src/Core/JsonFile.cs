using System;
using System.IO;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;

namespace LiveTool.Core
{
    /// <summary>Đọc/ghi JSON an toàn giữa nhiều tiến trình: ghi ra file tạm rồi thay thế (atomic).</summary>
    public static class JsonFile
    {
        public static T Read<T>(string path) where T : class
        {
            for (int attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    if (!File.Exists(path)) return null;
                    using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    {
                        if (fs.Length == 0) return null;
                        var ser = new DataContractJsonSerializer(typeof(T));
                        return (T)ser.ReadObject(fs);
                    }
                }
                catch (IOException) { Thread.Sleep(40); }
                catch (UnauthorizedAccessException) { Thread.Sleep(40); }
            }
            return null;
        }

        public static string Serialize<T>(T obj)
        {
            using (var ms = new MemoryStream())
            {
                var ser = new DataContractJsonSerializer(typeof(T));
                ser.WriteObject(ms, obj);
                return Encoding.UTF8.GetString(ms.ToArray());
            }
        }

        public static T Deserialize<T>(string json) where T : class
        {
            using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(json)))
            {
                var ser = new DataContractJsonSerializer(typeof(T));
                return (T)ser.ReadObject(ms);
            }
        }

        public static void Write<T>(string path, T obj)
        {
            byte[] data;
            using (var ms = new MemoryStream())
            {
                var ser = new DataContractJsonSerializer(typeof(T));
                ser.WriteObject(ms, obj);
                data = ms.ToArray();
            }
            WriteAllBytesAtomic(path, data);
        }

        public static void WriteAllBytesAtomic(string path, byte[] data)
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var tmp = path + "." + System.Diagnostics.Process.GetCurrentProcess().Id + ".tmp";
            File.WriteAllBytes(tmp, data);
            Exception last = null;
            for (int attempt = 0; attempt < 10; attempt++)
            {
                try
                {
                    if (File.Exists(path)) File.Replace(tmp, path, null, true);
                    else File.Move(tmp, path);
                    return;
                }
                catch (IOException ex) { last = ex; Thread.Sleep(30 + attempt * 20); }
                catch (UnauthorizedAccessException ex) { last = ex; Thread.Sleep(30 + attempt * 20); }
            }
            // Thay thế thất bại: ghi đè trực tiếp như phương án cuối.
            try
            {
                File.Copy(tmp, path, true);
                File.Delete(tmp);
            }
            catch
            {
                try { File.Delete(tmp); } catch { }
                if (last != null) throw last;
                throw;
            }
        }

        public static void WriteTextAtomic(string path, string text)
        {
            WriteAllBytesAtomic(path, new UTF8Encoding(false).GetBytes(text));
        }
    }
}
