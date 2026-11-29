using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Bente24.Server.Hosting;
using Bente24.Shared.Contracts;
using Bente24.Shared.Models;
using Bente24.Shared.Util;
using Newtonsoft.Json;

namespace Bente24.Server.Http
{
    public enum AuthLevel
    {
        Anonymous,
        User,
        Admin,
        Agent
    }

    /// <summary>Wird geworfen, um eine Fehlerantwort mit Statuscode zu senden.</summary>
    public class HttpError : Exception
    {
        public int StatusCode { get; private set; }

        public HttpError(int statusCode, string message) : base(message)
        {
            StatusCode = statusCode;
        }

        public static HttpError BadRequest(string msg) { return new HttpError(400, msg); }
        public static HttpError NotFound(string msg = "Nicht gefunden.") { return new HttpError(404, msg); }
        public static HttpError Forbidden(string msg = "Keine Berechtigung.") { return new HttpError(403, msg); }
        public static HttpError Unauthorized(string msg = "Nicht angemeldet.") { return new HttpError(401, msg); }
    }

    /// <summary>Text-Antwort (z.B. iPXE-Skripte).</summary>
    public class TextResult
    {
        public string Text { get; set; }
        public string ContentType { get; set; }

        public TextResult(string text, string contentType = "text/plain; charset=utf-8")
        {
            Text = text;
            ContentType = contentType;
        }
    }

    /// <summary>Marker: Handler hat die Antwort bereits selbst geschrieben.</summary>
    public sealed class Handled
    {
        public static readonly Handled Instance = new Handled();
        private Handled() { }
    }

    public class RequestContext
    {
        public HttpListenerContext Http { get; private set; }
        public HttpListenerRequest Request { get { return Http.Request; } }
        public HttpListenerResponse Response { get { return Http.Response; } }
        public Dictionary<string, string> RouteValues { get; private set; }
        public NameValueCollection Query { get { return Request.QueryString; } }
        public string Path { get; private set; }

        /// <summary>Angemeldeter Benutzer (Kopie aus der DB-Sicht beim Request-Beginn).</summary>
        public PortalUser User { get; set; }
        public string Token { get; set; }
        /// <summary>Bei Agent-Requests: authentifizierte Geräte-ID.</summary>
        public string AgentDeviceId { get; set; }

        public bool IsAdmin { get { return User != null && User.Role == UserRole.Admin; } }
        public string UserName { get { return User != null ? User.UserName : (AgentDeviceId != null ? "agent:" + AgentDeviceId : "anonym"); } }

        public RequestContext(HttpListenerContext http, string path)
        {
            Http = http;
            Path = path;
            RouteValues = new Dictionary<string, string>();
        }

        public string Route(string name)
        {
            string v;
            return RouteValues.TryGetValue(name, out v) ? v : null;
        }

        public string Q(string name)
        {
            return Request.QueryString[name];
        }

        public T Body<T>() where T : class
        {
            const int maxLength = 10 * 1024 * 1024;
            if (Request.ContentLength64 > maxLength) throw new HttpError(413, "Anfrage zu groß.");
            string text;
            using (var reader = new StreamReader(Request.InputStream, Encoding.UTF8))
                text = reader.ReadToEnd();
            if (string.IsNullOrWhiteSpace(text)) throw HttpError.BadRequest("Leere Anfrage.");
            try
            {
                var value = Json.Deserialize<T>(text);
                if (value == null) throw HttpError.BadRequest("Leere Anfrage.");
                return value;
            }
            catch (JsonException ex)
            {
                throw HttpError.BadRequest("Ungültiges JSON: " + ex.Message);
            }
        }
    }

    public delegate object RouteHandler(RequestContext ctx);

    public class Route
    {
        public string Method;
        public Regex Pattern;
        public List<string> ParamNames;
        public AuthLevel Auth;
        public RouteHandler Handler;
        public string Template;
    }

    public class Router
    {
        private readonly List<Route> _routes = new List<Route>();

        /// <summary>Template z.B. "/api/devices/{id}/jobs" oder "/pxe/files/{*path}".</summary>
        public void Map(string method, string template, AuthLevel auth, RouteHandler handler)
        {
            var names = new List<string>();
            var regex = "^" + Regex.Replace(Regex.Escape(template), @"\\\{(\\\*)?([a-zA-Z]+)\}", m =>
            {
                names.Add(m.Groups[2].Value);
                return m.Groups[1].Success ? "(.+)" : "([^/]+)";
            }) + "/?$";
            _routes.Add(new Route
            {
                Method = method,
                Pattern = new Regex(regex, RegexOptions.IgnoreCase | RegexOptions.Compiled),
                ParamNames = names,
                Auth = auth,
                Handler = handler,
                Template = template
            });
        }

        public void Get(string t, AuthLevel a, RouteHandler h) { Map("GET", t, a, h); }
        public void Post(string t, AuthLevel a, RouteHandler h) { Map("POST", t, a, h); }
        public void Put(string t, AuthLevel a, RouteHandler h) { Map("PUT", t, a, h); }
        public void Delete(string t, AuthLevel a, RouteHandler h) { Map("DELETE", t, a, h); }

        /// <summary>Sucht eine Route. methodMismatch = Pfad existiert, aber nicht für diese Methode.</summary>
        public Route Match(string method, string path, Dictionary<string, string> values, out bool methodMismatch)
        {
            methodMismatch = false;
            var effective = method == "HEAD" ? "GET" : method;
            foreach (var r in _routes)
            {
                var m = r.Pattern.Match(path);
                if (!m.Success) continue;
                if (!string.Equals(r.Method, effective, StringComparison.OrdinalIgnoreCase))
                {
                    methodMismatch = true;
                    continue;
                }
                values.Clear();
                for (int i = 0; i < r.ParamNames.Count; i++)
                    values[r.ParamNames[i]] = Uri.UnescapeDataString(m.Groups[i + 1].Value);
                return r;
            }
            return null;
        }
    }

    /// <summary>HttpListener-basierter Webserver.</summary>
    public class WebServer : IDisposable
    {
        private readonly HttpListener _listener = new HttpListener();
        private readonly Router _router;
        private readonly Func<RequestContext, Route, bool> _authenticate;
        private readonly Func<RequestContext, bool> _fallback;
        private volatile bool _running;

        /// <param name="authenticate">Prüft die Authentifizierung für die Route (wirft HttpError).</param>
        /// <param name="fallback">Für nicht gefundene Routen (z.B. statische Dateien). true = behandelt.</param>
        public WebServer(Router router, Func<RequestContext, Route, bool> authenticate, Func<RequestContext, bool> fallback)
        {
            _router = router;
            _authenticate = authenticate;
            _fallback = fallback;
        }

        public void Start(IList<string> prefixes, int port)
        {
            try
            {
                StartWith(prefixes);
            }
            catch (Exception ex)
            {
                Log.Warn("HTTP-Start mit " + string.Join(", ", prefixes) + " fehlgeschlagen (" + ex.Message + "), versuche http://*:" + port + "/");
                if (Platform.IsWindows)
                    Log.Warn("Tipp: als Administrator ausführen oder: netsh http add urlacl url=http://+:" + port + "/ user=Jeder");
                StartWith(new[] { "http://*:" + port + "/" });
            }
            _running = true;
            Task.Run(new Func<Task>(AcceptLoop));
        }

        private void StartWith(IEnumerable<string> prefixes)
        {
            if (_listener.IsListening) _listener.Stop();
            _listener.Prefixes.Clear();
            foreach (var p in prefixes) _listener.Prefixes.Add(p);
            _listener.Start();
            Log.Info("HTTP lauscht auf " + string.Join(", ", prefixes));
        }

        private async Task AcceptLoop()
        {
            while (_running)
            {
                HttpListenerContext ctx;
                try
                {
                    ctx = await _listener.GetContextAsync().ConfigureAwait(false);
                }
                catch (Exception)
                {
                    if (!_running) return;
                    continue;
                }
                var c = ctx;
                var _ = Task.Run(() => Handle(c));
            }
        }

        private void Handle(HttpListenerContext http)
        {
            var path = http.Request.Url.AbsolutePath;
            var ctx = new RequestContext(http, path);
            try
            {
                http.Response.Headers["X-Content-Type-Options"] = "nosniff";
                bool methodMismatch;
                var route = _router.Match(http.Request.HttpMethod, path, ctx.RouteValues, out methodMismatch);
                if (route == null)
                {
                    if (methodMismatch) throw new HttpError(405, "Methode nicht erlaubt.");
                    if (!path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase) && _fallback(ctx)) return;
                    throw HttpError.NotFound("Unbekannter Pfad: " + path);
                }
                _authenticate(ctx, route);
                var result = route.Handler(ctx);
                WriteResult(ctx, 200, result);
            }
            catch (HttpError e)
            {
                SafeWriteError(ctx, e.StatusCode, e.Message);
            }
            catch (Exception ex)
            {
                Log.Error(http.Request.HttpMethod + " " + path, ex);
                SafeWriteError(ctx, 500, "Interner Serverfehler: " + ex.Message);
            }
            finally
            {
                try { http.Response.Close(); } catch { }
            }
        }

        private static void SafeWriteError(RequestContext ctx, int status, string message)
        {
            try { WriteResult(ctx, status, new ErrorResponse { Error = message }); }
            catch { /* Verbindung bereits geschlossen */ }
        }

        public static void WriteResult(RequestContext ctx, int status, object result)
        {
            if (result is Handled) return;
            var resp = ctx.Response;
            resp.StatusCode = status;
            byte[] bytes;
            var text = result as TextResult;
            if (text != null)
            {
                resp.ContentType = text.ContentType;
                bytes = new UTF8Encoding(false).GetBytes(text.Text ?? string.Empty);
            }
            else
            {
                resp.ContentType = "application/json; charset=utf-8";
                bytes = new UTF8Encoding(false).GetBytes(Json.Serialize(result ?? new OkResponse()));
            }
            resp.Headers["Cache-Control"] = "no-store";
            resp.ContentLength64 = bytes.Length;
            if (ctx.Request.HttpMethod != "HEAD")
                resp.OutputStream.Write(bytes, 0, bytes.Length);
        }

        public void Dispose()
        {
            _running = false;
            try { _listener.Stop(); _listener.Close(); } catch { }
        }
    }
}
