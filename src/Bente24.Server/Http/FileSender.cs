using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace Bente24.Server.Http
{
    /// <summary>Liefert Dateien aus (mit HEAD- und einfacher Range-Unterstützung).</summary>
    public static class FileSender
    {
        private static readonly Dictionary<string, string> Mime = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { ".html", "text/html; charset=utf-8" },
            { ".htm", "text/html; charset=utf-8" },
            { ".js", "application/javascript; charset=utf-8" },
            { ".css", "text/css; charset=utf-8" },
            { ".json", "application/json; charset=utf-8" },
            { ".svg", "image/svg+xml" },
            { ".png", "image/png" },
            { ".jpg", "image/jpeg" },
            { ".jpeg", "image/jpeg" },
            { ".gif", "image/gif" },
            { ".ico", "image/x-icon" },
            { ".webp", "image/webp" },
            { ".woff", "font/woff" },
            { ".woff2", "font/woff2" },
            { ".txt", "text/plain; charset=utf-8" },
            { ".ipxe", "text/plain; charset=utf-8" },
            { ".cmd", "text/plain; charset=utf-8" },
            { ".ini", "text/plain; charset=utf-8" },
            { ".xml", "application/xml; charset=utf-8" },
            { ".zip", "application/zip" },
            { ".msi", "application/octet-stream" },
            { ".exe", "application/octet-stream" }
        };

        public static string MimeType(string path)
        {
            string m;
            return Mime.TryGetValue(Path.GetExtension(path) ?? "", out m) ? m : "application/octet-stream";
        }

        public static void Send(RequestContext ctx, string filePath, string contentType = null, bool noCache = false,
            string downloadName = null)
        {
            var resp = ctx.Response;
            var info = new FileInfo(filePath);
            long length = info.Length;
            long start = 0, end = length - 1;
            bool partial = false;

            var range = ctx.Request.Headers["Range"];
            if (!string.IsNullOrEmpty(range) && range.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase) && length > 0)
            {
                var spec = range.Substring(6).Split(',')[0].Trim();
                var dash = spec.IndexOf('-');
                long s, e;
                if (dash > 0 && long.TryParse(spec.Substring(0, dash), NumberStyles.None, CultureInfo.InvariantCulture, out s))
                {
                    start = s;
                    if (dash < spec.Length - 1 && long.TryParse(spec.Substring(dash + 1), NumberStyles.None, CultureInfo.InvariantCulture, out e))
                        end = Math.Min(e, length - 1);
                    partial = true;
                }
                else if (dash == 0 && long.TryParse(spec.Substring(1), NumberStyles.None, CultureInfo.InvariantCulture, out e))
                {
                    start = Math.Max(0, length - e);
                    partial = true;
                }
                if (partial && start > end)
                {
                    resp.StatusCode = 416;
                    resp.Headers["Content-Range"] = "bytes */" + length;
                    return;
                }
            }

            resp.StatusCode = partial ? 206 : 200;
            resp.ContentType = contentType ?? MimeType(filePath);
            resp.Headers["Accept-Ranges"] = "bytes";
            resp.Headers["Cache-Control"] = noCache ? "no-cache" : "public, max-age=300";
            resp.Headers["Last-Modified"] = info.LastWriteTimeUtc.ToString("R");
            if (downloadName != null)
                resp.Headers["Content-Disposition"] = "attachment; filename=\"" + downloadName.Replace("\"", "") + "\"";
            if (partial) resp.Headers["Content-Range"] = "bytes " + start + "-" + end + "/" + length;
            long count = length == 0 ? 0 : end - start + 1;
            resp.SendChunked = false;
            resp.ContentLength64 = count;
            if (ctx.Request.HttpMethod == "HEAD" || count == 0) return;

            using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920))
            {
                fs.Position = start;
                var buffer = new byte[81920];
                long remaining = count;
                while (remaining > 0)
                {
                    int read = fs.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
                    if (read <= 0) break;
                    resp.OutputStream.Write(buffer, 0, read);
                    remaining -= read;
                }
            }
        }
    }
}
