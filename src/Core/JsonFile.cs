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
                        var bytes = new byte[fs.Length];
                        int read = 0;
                        while (read < bytes.Length)
                        {
                            int n = fs.Read(bytes, read, bytes.Length - read);
                            if (n <= 0) break;
                            read += n;
                        }
                        // File bị cắt cụt (mất điện, ghi dở, sửa tay) thì DataContractJsonSerializer vẫn chấp nhận
                        // và điền giá trị mặc định cho trường thiếu: coi như hỏng, không dùng.
                        if (!IsComplete(bytes, read)) return null;
                        using (var ms = new MemoryStream(bytes, 0, read))
                        {
                            var ser = new DataContractJsonSerializer(typeof(T));
                            return (T)ser.ReadObject(ms);
                        }
                    }
                }
                catch (System.Runtime.Serialization.SerializationException) { return null; }
                catch (System.Xml.XmlException) { return null; }
                catch (IOException) { Thread.Sleep(40); }
                catch (UnauthorizedAccessException) { Thread.Sleep(40); }
            }
            return null;
        }

        /// <summary>JSON đầy đủ: bắt đầu bằng { và kết thúc bằng }, ngoặc cân bằng (bỏ qua nội dung chuỗi).</summary>
        static bool IsComplete(byte[] b, int len)
        {
            int depth = 0; bool inStr = false, esc = false, started = false, closed = false;
            for (int i = 0; i < len; i++)
            {
                byte c = b[i];
                if (inStr)
                {
                    if (esc) esc = false;
                    else if (c == (byte)'\\') esc = true;
                    else if (c == (byte)'"') inStr = false;
                    continue;
                }
                if (c == (byte)' ' || c == (byte)'\t' || c == (byte)'\r' || c == (byte)'\n' || c == 0xEF || c == 0xBB || c == 0xBF) continue;
                if (closed) return false;
                if (!started) { if (c != (byte)'{') return false; started = true; }
                if (c == (byte)'"') inStr = true;
                else if (c == (byte)'{' || c == (byte)'[') depth++;
                else if (c == (byte)'}' || c == (byte)']') { depth--; if (depth < 0) return false; if (depth == 0) closed = true; }
            }
            return started && closed && !inStr;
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
