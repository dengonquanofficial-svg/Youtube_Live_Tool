using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace LiveTool.Core
{
    public sealed class DriveFile
    {
        public string Id;
        public string Name;
        public string MimeType;
        public long Size;
        public string Md5;
    }

    /// <summary>
    /// Google Drive qua REST v3, không dùng SDK. Dùng OAuth client "Desktop app" của chính người dùng.
    /// Đóng đầy đủ HttpWebResponse khi lỗi, tự làm mới token khi gặp 401 giữa chừng,
    /// đọc hết header HTTP khi SignIn để tránh TCP RST, và chuẩn hoá tên file an toàn.
    /// </summary>
    public sealed class GoogleDrive
    {
        const string Scope = "https://www.googleapis.com/auth/drive.readonly";
        const string TokenUrl = "https://oauth2.googleapis.com/token";
        const string Api = "https://www.googleapis.com/drive/v3/files";

        static readonly HashSet<string> ReservedDeviceNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "CON", "PRN", "AUX", "NUL",
            "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
        };

        readonly string _clientId, _clientSecret, _refreshToken;
        string _accessToken;
        DateTime _expiresUtc = DateTime.MinValue;

        static GoogleDrive()
        {
            try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072; } catch { }
            if (ServicePointManager.DefaultConnectionLimit < 16)
                ServicePointManager.DefaultConnectionLimit = 16;
        }

        public GoogleDrive(RootSettings s)
        {
            _clientId = s.GoogleClientId;
            _clientSecret = Secret.Unprotect(s.GoogleClientSecretProtected) ?? "";
            _refreshToken = Secret.Unprotect(s.GoogleRefreshTokenProtected) ?? "";
            if (string.IsNullOrEmpty(_refreshToken))
                throw new Exception("Chưa kết nối Google Drive hoặc token không giải mã được trên máy này. Hãy kết nối lại trong Cài đặt chung.");
        }

        // ---------------- Đăng nhập ----------------

        static string B64Url(byte[] b)
        {
            return Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        static string RandomToken(int bytes)
        {
            var b = new byte[bytes];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(b);
            return B64Url(b);
        }

        public static string SignIn(string clientId, string clientSecret, CancellationToken ct)
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                int port = ((IPEndPoint)listener.LocalEndpoint).Port;
                var redirect = "http://127.0.0.1:" + port;
                var verifier = RandomToken(32);
                string challenge;
                using (var sha = SHA256.Create()) challenge = B64Url(sha.ComputeHash(Encoding.ASCII.GetBytes(verifier)));
                var state = RandomToken(16);
                var url = "https://accounts.google.com/o/oauth2/v2/auth?response_type=code" +
                          "&client_id=" + Uri.EscapeDataString(clientId) +
                          "&redirect_uri=" + Uri.EscapeDataString(redirect) +
                          "&scope=" + Uri.EscapeDataString(Scope) +
                          "&code_challenge=" + challenge + "&code_challenge_method=S256" +
                          "&state=" + state + "&access_type=offline&prompt=consent";
                using (Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })) { }

                var deadline = DateTime.UtcNow.AddMinutes(5);
                while (true)
                {
                    var accept = listener.AcceptTcpClientAsync();
                    while (!accept.Wait(300))
                    {
                        if (ct.IsCancellationRequested) throw new OperationCanceledException();
                        if (DateTime.UtcNow > deadline) throw new TimeoutException("Quá 5 phút chưa đăng nhập xong.");
                    }
                    try
                    {
                        using (var client = accept.Result)
                        using (var stream = client.GetStream())
                        {
                            stream.ReadTimeout = 5000;
                            var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, true);
                            var requestLine = reader.ReadLine() ?? "";
                            // Đọc hết các header HTTP còn lại để trình duyệt không nhận TCP RST.
                            try
                            {
                                string hdr;
                                while (!string.IsNullOrEmpty(hdr = reader.ReadLine())) { }
                            }
                            catch { }

                            var parts = requestLine.Split(' ');
                            var target = parts.Length > 1 ? parts[1] : "";
                            var q = ParseQuery(target.Contains("?") ? target.Substring(target.IndexOf('?') + 1) : "");
                            string code, error, st;
                            q.TryGetValue("code", out code);
                            q.TryGetValue("error", out error);
                            q.TryGetValue("state", out st);
                            bool done = code != null || error != null;
                            var html = done
                                ? (error == null ? "<h2>Đã kết nối Google Drive.</h2><p>Bạn có thể đóng tab này và quay lại Youtube Live Tool.</p>"
                                                 : "<h2>Kết nối bị huỷ: " + WebUtility.HtmlEncode(error) + "</h2>")
                                : "";
                            var body = Encoding.UTF8.GetBytes("<!DOCTYPE html><html><head><meta charset=\"utf-8\"><title>Youtube Live Tool</title></head><body style=\"font-family:Segoe UI,sans-serif;padding:40px\">" + html + "</body></html>");
                            var head = Encoding.ASCII.GetBytes((done ? "HTTP/1.1 200 OK" : "HTTP/1.1 404 Not Found") +
                                "\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: " + body.Length + "\r\nConnection: close\r\n\r\n");
                            stream.Write(head, 0, head.Length);
                            stream.Write(body, 0, body.Length);
                            stream.Flush();
                            try { client.Client.Shutdown(SocketShutdown.Send); } catch { }
                            if (!done) continue;
                            if (error != null) throw new Exception("Google từ chối: " + error);
                            if (st != state) throw new Exception("Phản hồi đăng nhập không hợp lệ (state không khớp).");
                            var resp = PostForm(TokenUrl,
                                "code=" + Uri.EscapeDataString(code) +
                                "&client_id=" + Uri.EscapeDataString(clientId) +
                                "&client_secret=" + Uri.EscapeDataString(clientSecret ?? "") +
                                "&redirect_uri=" + Uri.EscapeDataString(redirect) +
                                "&grant_type=authorization_code&code_verifier=" + verifier);
                            var tok = MiniJson.ParseObject(resp);
                            var refresh = MiniJson.GetStr(tok, "refresh_token", "");
                            if (string.IsNullOrEmpty(refresh))
                                throw new Exception("Google không trả về refresh token. Hãy thu hồi quyền cũ của ứng dụng trong tài khoản Google rồi thử lại.");
                            return refresh;
                        }
                    }
                    catch (IOException) { continue; }
                    catch (SocketException) { continue; }
                }
            }
            finally
            {
                listener.Stop();
            }
        }

        static Dictionary<string, string> ParseQuery(string q)
        {
            var d = new Dictionary<string, string>();
            foreach (var kv in q.Split('&'))
            {
                if (kv.Length == 0) continue;
                int eq = kv.IndexOf('=');
                var k = Uri.UnescapeDataString(eq < 0 ? kv : kv.Substring(0, eq));
                var v = eq < 0 ? "" : Uri.UnescapeDataString(kv.Substring(eq + 1).Replace('+', ' '));
                d[k] = v;
            }
            return d;
        }

        // ---------------- HTTP ----------------

        static string PostForm(string url, string form)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "POST";
            req.ContentType = "application/x-www-form-urlencoded";
            req.Timeout = 30000;
            var data = Encoding.ASCII.GetBytes(form);
            req.ContentLength = data.Length;
            using (var s = req.GetRequestStream()) s.Write(data, 0, data.Length);
            return ReadResponse(req);
        }

        static string ReadResponse(HttpWebRequest req)
        {
            try
            {
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    return sr.ReadToEnd();
            }
            catch (WebException ex)
            {
                using (var resp = ex.Response as HttpWebResponse)
                {
                    if (resp == null) throw new Exception("Lỗi mạng: " + ex.Message);
                    string body;
                    using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8)) body = sr.ReadToEnd();
                    throw new Exception("Google trả lỗi " + (int)resp.StatusCode + ": " + Shorten(body));
                }
            }
        }

        static string Shorten(string s)
        {
            s = (s ?? "").Replace("\r", " ").Replace("\n", " ");
            return s.Length > 300 ? s.Substring(0, 300) + "..." : s;
        }

        string AccessToken()
        {
            if (_accessToken != null && DateTime.UtcNow < _expiresUtc) return _accessToken;
            var resp = PostForm(TokenUrl,
                "client_id=" + Uri.EscapeDataString(_clientId) +
                "&client_secret=" + Uri.EscapeDataString(_clientSecret) +
                "&refresh_token=" + Uri.EscapeDataString(_refreshToken) +
                "&grant_type=refresh_token");
            var tok = MiniJson.ParseObject(resp);
            var access = MiniJson.GetStr(tok, "access_token", "");
            int exp = MiniJson.GetInt(tok, "expires_in", 3600);
            if (string.IsNullOrEmpty(access)) throw new Exception("Không lấy được access token từ Google.");
            _accessToken = access;
            _expiresUtc = DateTime.UtcNow.AddSeconds(Math.Max(60, exp - 120));
            return _accessToken;
        }

        HttpWebRequest Get(string url)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Headers[HttpRequestHeader.Authorization] = "Bearer " + AccessToken();
            req.Timeout = 30000;
            req.ReadWriteTimeout = 60000;
            req.AutomaticDecompression = DecompressionMethods.GZip;
            return req;
        }

        string ReadGet(string url)
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                var req = Get(url);
                try
                {
                    using (var resp = (HttpWebResponse)req.GetResponse())
                    using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                        return sr.ReadToEnd();
                }
                catch (WebException ex)
                {
                    using (var resp = ex.Response as HttpWebResponse)
                    {
                        if (resp != null && (int)resp.StatusCode == 401 && attempt == 0)
                        {
                            _accessToken = null;
                            _expiresUtc = DateTime.MinValue;
                            continue;
                        }
                        if (resp == null) throw new Exception("Lỗi mạng: " + ex.Message);
                        string body;
                        using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8)) body = sr.ReadToEnd();
                        throw new Exception("Google trả lỗi " + (int)resp.StatusCode + ": " + Shorten(body));
                    }
                }
            }
            throw new Exception("Không gọi được Google Drive API.");
        }

        // ---------------- Drive ----------------

        public static string ParseId(string link)
        {
            link = (link ?? "").Trim();
            var m = Regex.Match(link, @"/(?:file/d|folders|drive/folders)/([A-Za-z0-9_-]{10,})");
            if (m.Success) return m.Groups[1].Value;
            m = Regex.Match(link, @"[?&]id=([A-Za-z0-9_-]{10,})");
            if (m.Success) return m.Groups[1].Value;
            if (Regex.IsMatch(link, @"^[A-Za-z0-9_-]{10,}$")) return link;
            return null;
        }

        static DriveFile Map(Dictionary<string, object> j)
        {
            return new DriveFile
            {
                Id = MiniJson.GetStr(j, "id", ""),
                Name = MiniJson.GetStr(j, "name", ""),
                MimeType = MiniJson.GetStr(j, "mimeType", ""),
                Size = MiniJson.GetLong(j, "size", 0),
                Md5 = MiniJson.GetStr(j, "md5Checksum", "")
            };
        }

        public List<DriveFile> Resolve(string link)
        {
            var id = ParseId(link);
            if (id == null) throw new Exception("Link Google Drive không hợp lệ.");
            var meta = MiniJson.ParseObject(ReadGet(Api + "/" + id + "?fields=id,name,mimeType,size,md5Checksum&supportsAllDrives=true"));
            var result = new List<DriveFile>();
            if (MiniJson.GetStr(meta, "mimeType", "") == "application/vnd.google-apps.folder")
            {
                string page = null;
                do
                {
                    var q = Uri.EscapeDataString("'" + id + "' in parents and trashed=false and mimeType contains 'video/'");
                    var url = Api + "?q=" + q + "&orderBy=name&pageSize=1000&supportsAllDrives=true&includeItemsFromAllDrives=true" +
                              "&fields=" + Uri.EscapeDataString("nextPageToken,files(id,name,mimeType,size,md5Checksum)") +
                              (page != null ? "&pageToken=" + Uri.EscapeDataString(page) : "");
                    var list = MiniJson.ParseObject(ReadGet(url));
                    var files = MiniJson.GetList(list, "files");
                    if (files != null)
                        foreach (var f in files)
                        {
                            var fd = f as Dictionary<string, object>;
                            if (fd != null) result.Add(Map(fd));
                        }
                    page = MiniJson.GetStr(list, "nextPageToken", "");
                } while (!string.IsNullOrEmpty(page));
            }
            else
            {
                var mime = MiniJson.GetStr(meta, "mimeType", "");
                if (!string.IsNullOrEmpty(mime) && mime.StartsWith("application/vnd.google-apps", StringComparison.Ordinal))
                    throw new Exception("Đây là tài liệu Google (không phải file video).");
                result.Add(Map(meta));
            }
            return result;
        }

        /// <summary>Chuẩn hoá tên file: lọc ký tự cấm, dấu chấm/khoảng trắng cuối, tên thiết bị Windows và cắt độ dài an toàn.</summary>
        public static string SafeFileName(string name)
        {
            name = name ?? "";
            foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            name = name.Trim().TrimEnd('.', ' ');
            if (string.IsNullOrWhiteSpace(name)) name = "video.mp4";
            var ext = Path.GetExtension(name);
            if (string.IsNullOrEmpty(ext))
            {
                ext = ".mp4";
                name += ext;
            }
            var baseName = Path.GetFileNameWithoutExtension(name).Trim().TrimEnd('.', ' ');
            if (string.IsNullOrWhiteSpace(baseName)) baseName = "video";

            int dotIdx = baseName.IndexOf('.');
            var stem = dotIdx >= 0 ? baseName.Substring(0, dotIdx) : baseName;
            if (ReservedDeviceNames.Contains(stem)) baseName = "_" + baseName;
            if (baseName.Length > 100) baseName = baseName.Substring(0, 100).TrimEnd('.', ' ');
            if (ext.Length > 12) ext = ext.Substring(0, 12);
            return baseName + ext;
        }

        public void Download(DriveFile f, string dest, Action<long, long> progress, CancellationToken ct)
        {
            var part = dest + ".part";
            int attempts = 0;
            bool refreshedOn401 = false;
            try
            {
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        long have = File.Exists(part) ? new FileInfo(part).Length : 0;
                        if (f.Size > 0 && have >= f.Size) break;
                        var req = Get(Api + "/" + f.Id + "?alt=media&supportsAllDrives=true");
                        if (have > 0) req.AddRange(have);
                        using (var resp = (HttpWebResponse)req.GetResponse())
                        {
                            bool append = have > 0 && resp.StatusCode == HttpStatusCode.PartialContent;
                            if (!append) have = 0;
                            using (var src = resp.GetResponseStream())
                            using (var dst = new FileStream(part, append ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
                            {
                                var buf = new byte[1 << 20];
                                int n;
                                long done = have;
                                var lastReport = DateTime.MinValue;
                                while ((n = src.Read(buf, 0, buf.Length)) > 0)
                                {
                                    ct.ThrowIfCancellationRequested();
                                    dst.Write(buf, 0, n);
                                    done += n;
                                    if ((DateTime.UtcNow - lastReport).TotalMilliseconds > 300 && progress != null)
                                    {
                                        progress(done, f.Size);
                                        lastReport = DateTime.UtcNow;
                                    }
                                }
                            }
                        }
                        break;
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex)
                    {
                        var wex = ex as WebException;
                        using (var resp = wex != null ? wex.Response as HttpWebResponse : null)
                        {
                            if (resp != null && (int)resp.StatusCode == 401 && !refreshedOn401)
                            {
                                refreshedOn401 = true;
                                _accessToken = null;
                                _expiresUtc = DateTime.MinValue;
                                continue;
                            }
                            if (resp != null && (int)resp.StatusCode == 416)
                            {
                                TryDelete(part);
                            }
                            else if (resp != null && ((int)resp.StatusCode == 401 || (int)resp.StatusCode == 403 || (int)resp.StatusCode == 404))
                            {
                                throw new Exception("Không có quyền tải \"" + f.Name + "\" (" + (int)resp.StatusCode + "). Kiểm tra tài khoản đã kết nối có quyền xem file này.");
                            }
                        }
                        attempts++;
                        if (attempts >= 5) throw new Exception("Tải \"" + f.Name + "\" thất bại sau 5 lần: " + ex.Message);
                        for (int i = 0; i < attempts * 10 && !ct.IsCancellationRequested; i++) Thread.Sleep(300);
                    }
                }

                var len = new FileInfo(part).Length;
                if (f.Size > 0 && len != f.Size)
                {
                    TryDelete(part);
                    throw new Exception("File tải về không đủ dung lượng (" + len + "/" + f.Size + " byte).");
                }
                if (!string.IsNullOrEmpty(f.Md5))
                {
                    if (progress != null) progress(len, len);
                    string md5;
                    using (var h = MD5.Create())
                    using (var fs = new FileStream(part, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20))
                        md5 = BitConverter.ToString(h.ComputeHash(fs)).Replace("-", "").ToLowerInvariant();
                    if (!string.Equals(md5, f.Md5, StringComparison.OrdinalIgnoreCase))
                    {
                        TryDelete(part);
                        throw new Exception("File \"" + f.Name + "\" tải về bị hỏng (md5 không khớp), hãy thử lại.");
                    }
                }
                if (File.Exists(dest)) File.Delete(dest);
                File.Move(part, dest);
            }
            catch
            {
                TryDelete(part);
                throw;
            }
        }

        static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }
}
