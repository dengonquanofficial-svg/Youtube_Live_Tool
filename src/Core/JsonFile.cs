using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace LiveTool.Core
{
    /// <summary>
    /// Đọc/ghi JSON an toàn giữa nhiều tiến trình và đa luồng:
    /// ghi ra file tạm riêng biệt (PID + GUID) kèm Flush(true), rồi thay thế atomic.
    /// Hỗ trợ file có UTF-8 BOM (Notepad Windows 7) và từ chối file cắt cụt / chứa byte NUL.
    /// </summary>
    public static class JsonFile
    {
        static readonly Encoding Utf8NoBom = new UTF8Encoding(false);

        public static Dictionary<string, object> ReadDict(string path)
        {
            for (int attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    if (!File.Exists(path)) return null;
                    using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    {
                        if (fs.Length == 0 || fs.Length > 32 * 1024 * 1024) return null;
                        var bytes = new byte[fs.Length];
                        int read = 0;
                        while (read < bytes.Length)
                        {
                            int n = fs.Read(bytes, read, bytes.Length - read);
                            if (n <= 0) break;
                            read += n;
                        }
                        int offset = (read >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) ? 3 : 0;
                        if (!IsComplete(bytes, offset, read))
                        {
                            if (attempt < 4) { Thread.Sleep(40); continue; }
                            return null;
                        }
                        var json = Encoding.UTF8.GetString(bytes, offset, read - offset);
                        return MiniJson.ParseObject(json);
                    }
                }
                catch (FormatException)
                {
                    if (attempt < 4) { Thread.Sleep(40); continue; }
                    return null;
                }
                catch (IOException) { Thread.Sleep(40); }
                catch (UnauthorizedAccessException) { Thread.Sleep(40); }
            }
            return null;
        }

        public static T Read<T>(string path, Func<Dictionary<string, object>, T> mapper) where T : class
        {
            var dict = ReadDict(path);
            if (dict == null) return null;
            try { return mapper(dict); }
            catch { return null; }
        }

        /// <summary>JSON đầy đủ: bắt đầu bằng {, kết thúc bằng }, ngoặc cân bằng, không có byte NUL.</summary>
        static bool IsComplete(byte[] b, int start, int len)
        {
            int depth = 0;
            bool inStr = false, esc = false, started = false, closed = false;
            for (int i = start; i < len; i++)
            {
                byte c = b[i];
                if (c == 0) return false;
                if (inStr)
                {
                    if (esc) esc = false;
                    else if (c == (byte)'\\') esc = true;
                    else if (c == (byte)'"') inStr = false;
                    continue;
                }
                if (c == (byte)' ' || c == (byte)'\t' || c == (byte)'\r' || c == (byte)'\n') continue;
                if (closed) return false;
                if (!started) { if (c != (byte)'{') return false; started = true; }
                if (c == (byte)'"') inStr = true;
                else if (c == (byte)'{' || c == (byte)'[') depth++;
                else if (c == (byte)'}' || c == (byte)']')
                {
                    depth--;
                    if (depth < 0) return false;
                    if (depth == 0) closed = true;
                }
            }
            return started && closed && !inStr;
        }

        public static void WriteDict(string path, Dictionary<string, object> obj, bool indent = false, bool flushToDisk = true)
        {
            var json = MiniJson.Stringify(obj, indent);
            WriteAllBytesAtomic(path, Utf8NoBom.GetBytes(json), flushToDisk);
        }

        public static void WriteAllBytesAtomic(string path, byte[] data, bool flushToDisk = true)
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var tmp = path + "." + Process.GetCurrentProcess().Id + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp";
            Exception last = null;
            try
            {
                using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 4096))
                {
                    fs.Write(data, 0, data.Length);
                    if (flushToDisk) fs.Flush(true);
                }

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
                    TryDelete(tmp);
                    return;
                }
                catch
                {
                    if (last != null) throw last;
                    throw;
                }
            }
            finally
            {
                TryDelete(tmp);
            }
        }

        public static void WriteTextAtomic(string path, string text, bool flushToDisk = true)
        {
            WriteAllBytesAtomic(path, Utf8NoBom.GetBytes(text ?? ""), flushToDisk);
        }

        static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }
}
