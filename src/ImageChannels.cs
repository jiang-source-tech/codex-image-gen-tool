using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

public class Channel
{
    public Channel()
    {
        SupportsGeneration = true;
        SupportsReferenceImages = true;
        SupportsModelDiscovery = true;
    }
    public string Name { get; set; }
    public string BaseUrl { get; set; }
    public string Model { get; set; }
    public List<string> Models { get; set; }
    public string EncryptedKey { get; set; }
    public bool SupportsGeneration { get; set; }
    public bool SupportsReferenceImages { get; set; }
    public bool SupportsModelDiscovery { get; set; }
    public List<string> ModelIds()
    {
        return (Models ?? new List<string>()).Concat(new[] { Model })
            .Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal).ToList();
    }
    public override string ToString() { return Name; }
}

public class ChannelSettings
{
    public List<Channel> Channels { get; set; }
    public string Active { get; set; }
    public ChannelSettings() { Channels = new List<Channel>(); }
}

public class ChannelStore
{
    private readonly string path;
    public ChannelStore(string path) { this.path = path; }
    public static ChannelStore ForCurrentUser()
    {
        return new ChannelStore(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ImageChannels", "channels.json"));
    }

    public ChannelSettings Load()
    {
        if (!File.Exists(path)) return new ChannelSettings();
        using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var reader = new StreamReader(file, Encoding.UTF8))
            return new JavaScriptSerializer().Deserialize<ChannelSettings>(reader.ReadToEnd());
    }

    // Optional per-user preference; never reorder the settings or persist a failover.
    public IEnumerable<Channel> Backups(ChannelSettings settings)
    {
        var order = Path.Combine(Path.GetDirectoryName(path), "fallback-order.txt");
        if (!File.Exists(order)) return settings.Channels;
        var names = File.ReadAllLines(order, Encoding.UTF8).Select(line => line.Trim()).ToList();
        return settings.Channels.OrderBy(channel =>
        {
            var index = names.FindIndex(name => string.Equals(name, channel.Name, StringComparison.OrdinalIgnoreCase));
            return index < 0 ? int.MaxValue : index;
        });
    }

    public void Save(ChannelSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, new JavaScriptSerializer().Serialize(settings), Encoding.UTF8);
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
        }
        finally { File.Delete(temp); }
    }

    public static string Protect(string key)
    {
        return Convert.ToBase64String(ProtectedData.Protect(
            Encoding.UTF8.GetBytes(key), null, DataProtectionScope.CurrentUser));
    }

    public static string Unprotect(string encryptedKey)
    {
        return Encoding.UTF8.GetString(ProtectedData.Unprotect(
            Convert.FromBase64String(encryptedKey), null, DataProtectionScope.CurrentUser));
    }
}

public sealed class ReferenceImage
{
    public byte[] Bytes { get; private set; }
    public string Format { get; private set; }

    public static ReferenceImage Load(string path)
    {
        var bytes = File.ReadAllBytes(path);
        using (var stream = new MemoryStream(bytes))
        {
            try
            {
                using (var image = Image.FromStream(stream, true, true))
                {
                    if (image.RawFormat.Equals(ImageFormat.Png)) return new ReferenceImage { Bytes = bytes, Format = "png" };
                    if (image.RawFormat.Equals(ImageFormat.Jpeg)) return new ReferenceImage { Bytes = bytes, Format = "jpeg" };
                }
            }
            catch (ArgumentException) { }
        }
        throw new ArgumentException("请选择有效的 PNG 或 JPEG 参考图。");
    }

    public static ReferenceImage Pick(IWin32Window owner)
    {
        using (var dialog = new OpenFileDialog { Title = "选择参考图", Filter = "参考图|*.png;*.jpg;*.jpeg" })
            return dialog.ShowDialog(owner) == DialogResult.OK ? Load(dialog.FileName) : null;
    }
}

public sealed class ChannelFailure : Exception
{
    public ChannelFailure(string message) : base(message) { }
}

public static class ImageApi
{
    private static readonly HttpClient Generation = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
    { Timeout = TimeSpan.FromMinutes(5) };
    private static readonly HttpClient Discovery = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
    { Timeout = TimeSpan.FromSeconds(15) };
    private static readonly HttpClient Downloads = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
    private const string GeneratePath = "/images/generations";

    public static Uri Endpoint(string text)
    {
        Uri address;
        if (!Uri.TryCreate(text, UriKind.Absolute, out address) || !string.IsNullOrEmpty(address.UserInfo) ||
            !string.IsNullOrEmpty(address.Query) || !string.IsNullOrEmpty(address.Fragment) ||
            (address.Scheme != "https" && !(address.Scheme == "http" && address.IsLoopback)))
            throw new ArgumentException("请输入 HTTPS Base URL。localhost 可以使用 HTTP。");
        var url = address.AbsoluteUri.TrimEnd('/');
        return new Uri(url.EndsWith(GeneratePath, StringComparison.OrdinalIgnoreCase)
            ? url : url + GeneratePath);
    }

    public static async Task<string[]> ListModels(string baseUrl, string key)
    {
        var endpoint = Endpoint(baseUrl).AbsoluteUri;
        var modelsUrl = endpoint.Substring(0, endpoint.Length - GeneratePath.Length) + "/models";
        var json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        using (var request = new HttpRequestMessage(HttpMethod.Get, modelsUrl))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            using (var response = await Discovery.SendAsync(request).ConfigureAwait(false))
            {
                var text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                EnsureSuccess(response, text, key, json);
                var result = json.Deserialize<ModelResponse>(text);
                if (result == null || result.data == null)
                    throw new InvalidOperationException("渠道没有返回兼容的模型列表。你可以手动填写模型 ID。");
                return result.data.Where(item => item != null && !string.IsNullOrWhiteSpace(item.id))
                    .Select(item => item.id.Trim()).Distinct(StringComparer.Ordinal)
                    .OrderBy(id => id, StringComparer.OrdinalIgnoreCase).ToArray();
            }
        }
    }

    private static void EnsureSuccess(HttpResponseMessage response, string text, string key, JavaScriptSerializer json)
    {
        if (response.IsSuccessStatusCode) return;
        ErrorResponse error = null;
        try { error = json.Deserialize<ErrorResponse>(text); }
        catch (ArgumentException) { }
        catch (InvalidOperationException) { }
        var message = error == null || error.error == null ? "" : (error.error.message ?? "");
        message = message.Replace(key, "••••").Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (message.Length > 240) message = message.Substring(0, 240) + "…";
        var status = (int)response.StatusCode;
        var detail = "渠道返回 HTTP " + status + "。 " + message;
        var reason = error == null || error.error == null ? "" :
            error.error.code + " " + error.error.type + " " + error.error.message;
        if (Regex.IsMatch(reason, "content.policy|content.filter|safety|moderation|policy.violation|审核|违规|安全策略", RegexOptions.IgnoreCase))
            throw new InvalidOperationException(detail);
        // Only retry bad requests known to describe the provider's capabilities.
        if (status == 401 || status == 402 || status == 404 || status == 405 ||
            status == 415 || status == 429 || status >= 500 ||
            ((status == 400 || status == 422) && Regex.IsMatch(reason,
                "requires a JSON body|HTTPS URLs|multipart|model_not_found|unsupported.model|does not support|不支持参考图",
                RegexOptions.IgnoreCase)))
            throw new ChannelFailure(detail);
        throw new InvalidOperationException(detail);
    }

    public static async Task<Bitmap> Generate(Channel channel, string prompt, string model, string size,
        ReferenceImage reference, CancellationToken token)
    {
        string key = ChannelStore.Unprotect(channel.EncryptedKey);
        var json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        var endpoint = Endpoint(channel.BaseUrl);
        if (reference != null) endpoint = new Uri(endpoint, "edits");
        using (var request = new HttpRequestMessage(HttpMethod.Post, endpoint))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            var payload = new Dictionary<string, string> { { "model", model }, { "prompt", prompt } };
            if (!string.IsNullOrWhiteSpace(size)) payload.Add("size", size.Trim());
            if (reference == null)
                request.Content = new StringContent(json.Serialize(payload), Encoding.UTF8, "application/json");
            else
            {
                var form = new MultipartFormDataContent();
                request.Content = form;
                foreach (var field in payload) form.Add(new StringContent(field.Value, Encoding.UTF8), field.Key);
                var file = new ByteArrayContent(reference.Bytes);
                file.Headers.ContentType = new MediaTypeHeaderValue("image/" + reference.Format);
                form.Add(file, "image", "reference." + reference.Format);
            }
            HttpResponseMessage response;
            try { response = await Generation.SendAsync(request, token).ConfigureAwait(false); }
            catch (HttpRequestException ex)
            {
                var network = ex.GetBaseException() as WebException ?? ex.InnerException as WebException;
                if (network != null && (network.Status == WebExceptionStatus.NameResolutionFailure ||
                    network.Status == WebExceptionStatus.ConnectFailure))
                    throw new ChannelFailure("无法连接渠道。");
                throw new InvalidOperationException("网络中断，无法确认渠道是否已受理，已停止重试。", ex);
            }
            using (response)
            {
                // JSON is UTF-8. Some gateways declare an invalid charset even for error JSON.
                var text = Encoding.UTF8.GetString(await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false)).TrimStart('\uFEFF');
                EnsureSuccess(response, text, key, json);
                if (response.StatusCode == HttpStatusCode.Accepted)
                    throw new InvalidOperationException("渠道已受理请求，未重复提交。");
                ImageResponse images;
                try { images = json.Deserialize<ImageResponse>(text); }
                catch (ArgumentException) { throw new ChannelFailure("渠道返回的不是有效的图片响应。"); }
                catch (InvalidOperationException) { throw new ChannelFailure("渠道返回的不是有效的图片响应。"); }
                var item = images == null || images.data == null ? null : images.data.FirstOrDefault();
                if (item == null)
                {
                    if (images != null && images.error != null)
                        throw new InvalidOperationException("渠道返回了业务错误，已停止重试。");
                    throw new ChannelFailure("渠道没有返回图片。");
                }
                byte[] bytes;
                Uri downloadUrl;
                if (!string.IsNullOrWhiteSpace(item.b64_json))
                {
                    try { bytes = Convert.FromBase64String(item.b64_json); }
                    catch (FormatException) { throw new ChannelFailure("渠道返回的图片编码无效。"); }
                }
                else if (Uri.TryCreate(item.url, UriKind.Absolute, out downloadUrl) &&
                    (downloadUrl.Scheme == "https" || (downloadUrl.Scheme == "http" && downloadUrl.IsLoopback)) &&
                    string.IsNullOrEmpty(downloadUrl.UserInfo))
                {
                    using (var download = await Downloads.GetAsync(downloadUrl, token).ConfigureAwait(false))
                    {
                        download.EnsureSuccessStatusCode();
                        bytes = await download.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                    }
                }
                else throw new ChannelFailure("渠道需要返回 data[0].b64_json 或 data[0].url。");

                using (var stream = new MemoryStream(bytes))
                {
                    try
                    {
                        using (var image = Image.FromStream(stream, true, true))
                            return new Bitmap(image);
                    }
                    catch (ArgumentException)
                    {
                        throw new ChannelFailure("无法预览返回的图片，请让渠道返回 PNG 或 JPEG。");
                    }
                }
            }
        }
    }

    public class ImageResponse : ErrorResponse { public List<ImageEntry> data { get; set; } }
    public class ImageEntry { public string b64_json { get; set; } public string url { get; set; } }
    public class ErrorResponse { public ErrorEntry error { get; set; } }
    public class ErrorEntry { public string message { get; set; } public string code { get; set; } public string type { get; set; } }
    public class ModelResponse { public List<ModelEntry> data { get; set; } }
    public class ModelEntry { public string id { get; set; } }
}

public static class CodexConfig
{
    public static void SyncOpenAi(string baseUrl, string apiKey)
    {
        var root = Environment.GetEnvironmentVariable("CODEX_HOME");
        if (string.IsNullOrWhiteSpace(root))
            root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
        Directory.CreateDirectory(root);
        var configPath = Path.Combine(root, "config.toml");
        var authPath = Path.Combine(root, "auth.json");
        if (!File.Exists(configPath)) throw new FileNotFoundException("找不到 Codex 配置文件。", configPath);

        var oldConfig = File.ReadAllText(configPath, Encoding.UTF8);
        var oldAuthExists = File.Exists(authPath);
        var oldAuth = oldAuthExists ? File.ReadAllText(authPath, Encoding.UTF8) : null;
        // Keep the user's active model provider (for example, a Codex++ gateway)
        // intact. These OpenAI-specific settings are consumed by image generation.
        var config = SetTopLevel(oldConfig, "openai_base_url", baseUrl.TrimEnd('/'));
        var auth = new Dictionary<string, object>();
        if (oldAuthExists)
        {
            var existing = new JavaScriptSerializer().DeserializeObject(oldAuth)
                as Dictionary<string, object>;
            if (existing != null) auth = existing;
        }
        auth["OPENAI_API_KEY"] = apiKey;
        var authText = new JavaScriptSerializer().Serialize(auth);

        Backup(configPath);
        Backup(authPath);
        try
        {
            AtomicWrite(configPath, config);
            AtomicWrite(authPath, authText);
        }
        catch
        {
            AtomicWrite(configPath, oldConfig);
            if (oldAuthExists) AtomicWrite(authPath, oldAuth);
            else if (File.Exists(authPath)) File.Delete(authPath);
            throw;
        }
    }

    public static void RestoreBackup()
    {
        var root = Environment.GetEnvironmentVariable("CODEX_HOME");
        if (string.IsNullOrWhiteSpace(root))
            root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
        var configPath = Path.Combine(root, "config.toml");
        var authPath = Path.Combine(root, "auth.json");
        var configBackup = configPath + ".bak";
        var authBackup = authPath + ".bak";
        if (!File.Exists(configBackup) && !File.Exists(authBackup))
            throw new FileNotFoundException("没有找到可恢复的 Codex 备份。");
        if (File.Exists(configBackup)) AtomicWrite(configPath, File.ReadAllText(configBackup, Encoding.UTF8));
        if (File.Exists(authBackup)) AtomicWrite(authPath, File.ReadAllText(authBackup, Encoding.UTF8));
    }

    private static string SetTopLevel(string text, string key, string value)
    {
        var line = key + " = \"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        var pattern = new Regex(@"(?m)^" + Regex.Escape(key) + @"\s*=.*(?:\r?\n|$)");
        if (pattern.IsMatch(text)) return pattern.Replace(text, line + Environment.NewLine, 1);
        return line + Environment.NewLine + text;
    }

    private static void Backup(string path)
    {
        if (!File.Exists(path)) return;
        var backup = path + ".bak";
        File.Copy(path, backup, true);
    }

    private static void AtomicWrite(string path, string text)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, text, new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}

public static class Program
{
    public static string Message(Exception error)
    {
        if (error is OperationCanceledException) return "请求已取消或超时，未继续尝试其他渠道。";
        if (error is CryptographicException) return "当前 Windows 用户无法解密该密钥，请重新填写并保存。";
        return error.Message;
    }

    public static void GenerateFromArgs(ChannelStore store, string[] args)
    {
        if (args.Length != 4 || args[0] != "--generate")
            throw new ArgumentException("用法：ImageChannels.exe --generate <渠道名；- 使用当前渠道> <UTF-8 提示词文件> <PNG 输出路径>");
        GenerateToFile(store, args[1] == "-" ? null : args[1], File.ReadAllText(args[2], Encoding.UTF8), args[3],
            allowFallback: args[1] == "-");
    }

    public static object GenerateToFile(ChannelStore store, string channelName, string prompt, string output,
        string size = null, string model = null, ReferenceImage reference = null, bool allowFallback = false,
        CancellationToken token = default(CancellationToken))
    {
        var settings = store.Load();
        var requested = string.IsNullOrWhiteSpace(channelName) ? settings.Active : channelName;
        var channel = settings.Channels.Find(item => string.Equals(item.Name, requested, StringComparison.OrdinalIgnoreCase));
        if (channel == null) throw new ArgumentException(string.IsNullOrWhiteSpace(requested)
            ? "还没有配置当前渠道，请打开生图渠道面板保存一个渠道。"
            : "找不到渠道「" + requested + "」。请从已保存的渠道中选择。");
        if (!string.IsNullOrWhiteSpace(model) && !channel.ModelIds().Contains(model, StringComparer.Ordinal))
            throw new ArgumentException("渠道「" + channel.Name + "」没有保存模型「" + model + "」。请先在管理渠道中添加它。");
        if (!Directory.Exists(Path.GetDirectoryName(Path.GetFullPath(output))))
            throw new DirectoryNotFoundException("输出目录不存在，请先创建目录。");
        if (File.Exists(output) || Directory.Exists(output)) throw new IOException("输出文件已存在。请选择一个新文件名。");
        var target = RequestedSize(size);
        var result = GenerateWithFallback(store, settings, channel, prompt, model, size, reference,
            allowFallback, token).GetAwaiter().GetResult();
        using (var image = result.Image)
        using (var resized = Fit(image, target))
        {
            token.ThrowIfCancellationRequested();
            var final = resized ?? image;
            using (var file = new FileStream(output, FileMode.CreateNew, FileAccess.Write))
                final.Save(file, ImageFormat.Png);
            return new { path = output, channel = result.Channel.Name, model = result.Model,
                attempts = result.Attempts, size = final.Width + "x" + final.Height,
                source_size = image.Width + "x" + image.Height };
        }
    }

    private static Size RequestedSize(string size)
    {
        var match = Regex.Match((size ?? "").Trim(), @"^([0-9]+)[xX]([0-9]+)$");
        if (!match.Success) return Size.Empty; // Provider-specific aliases, e.g. "auto".
        int width, height;
        if (!int.TryParse(match.Groups[1].Value, out width) || !int.TryParse(match.Groups[2].Value, out height)
            || width < 1 || height < 1 || width > 16384 || height > 16384 || (long)width * height > 67108864)
            throw new ArgumentException("输出尺寸无效或过大。");
        return new Size(width, height);
    }

    private static Bitmap Fit(Bitmap image, Size target)
    {
        if (target.IsEmpty || image.Size == target) return null;
        var result = new Bitmap(target.Width, target.Height);
        var scale = Math.Min((double)target.Width / image.Width, (double)target.Height / image.Height);
        int width = Math.Max(1, (int)Math.Round(image.Width * scale));
        int height = Math.Max(1, (int)Math.Round(image.Height * scale));
        using (var graphics = Graphics.FromImage(result))
        using (var attributes = new ImageAttributes())
        {
            graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            attributes.SetWrapMode(System.Drawing.Drawing2D.WrapMode.TileFlipXY);
            graphics.DrawImage(image, new Rectangle((target.Width - width) / 2, (target.Height - height) / 2, width, height),
                0, 0, image.Width, image.Height, GraphicsUnit.Pixel, attributes);
        }
        return result;
    }

    public sealed class GeneratedImage
    {
        public Channel Channel;
        public string Model;
        public Bitmap Image;
        public List<string> Attempts = new List<string>();
    }

    public static async Task<GeneratedImage> GenerateWithFallback(ChannelStore store, ChannelSettings settings, Channel primary, string prompt,
        string model, string size, ReferenceImage reference, bool allowFallback, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(prompt)) throw new ArgumentException("请填写提示词。");
        if (primary == null) throw new ArgumentNullException("primary");
        var result = new GeneratedImage();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        IEnumerable<Channel> candidates = new[] { primary };
        if (allowFallback) candidates = candidates.Concat(store.Backups(settings));
        var failures = new List<string>();
        foreach (var candidate in candidates)
        {
            token.ThrowIfCancellationRequested();
            if (!seen.Add(candidate.Name)) continue;
            if (!candidate.SupportsGeneration)
            { failures.Add(candidate.Name + "：未启用文生图"); continue; }
            if (reference != null && !candidate.SupportsReferenceImages)
            { failures.Add(candidate.Name + "：未启用参考图"); continue; }
            var candidateModel = string.IsNullOrWhiteSpace(model) ? candidate.Model : model;
            if (string.IsNullOrWhiteSpace(candidateModel) || !candidate.ModelIds().Contains(candidateModel, StringComparer.Ordinal))
            { failures.Add(candidate.Name + "：没有可用模型"); continue; }
            try
            {
                result.Attempts.Add(candidate.Name);
                result.Image = await ImageApi.Generate(candidate, prompt, candidateModel, size, reference, token)
                    .ConfigureAwait(false);
                result.Channel = candidate;
                result.Model = candidateModel;
                return result;
            }
            catch (ChannelFailure failure)
            {
                failures.Add(candidate.Name + "：" + failure.Message);
            }
        }
        throw new InvalidOperationException((allowFallback ? "所有可尝试渠道均失败：" : "生图失败：") +
            Environment.NewLine + string.Join(Environment.NewLine, failures));
    }

    [STAThread]
    public static int Main(string[] args)
    {
        ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
        var store = ChannelStore.ForCurrentUser();
        if (args.Length == 1 && args[0] == "--mcp") return ImageMcp.Run(store);
        bool openSettings = args.Length == 1 && args[0] == "--settings";
        if (args.Length != 0 && !openSettings)
        {
            try
            {
                GenerateFromArgs(store, args);
                return 0;
            }
            catch (Exception ex)
            {
                using (var error = new StreamWriter(Console.OpenStandardError(), new UTF8Encoding(false)))
                    error.WriteLine(Message(ex));
                return 1;
            }
        }

        bool created;
        using (var request = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\ImageChannels.OpenSettings"))
        using (var instance = new Mutex(false, "Local\\ImageChannels.Desktop", out created))
        {
            if (!created)
            {
                if (openSettings) request.Set();
                return 0;
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            try
            {
                using (var window = new ImageWindow(store))
                using (var timer = new System.Windows.Forms.Timer { Interval = 400 })
                {
                    if (openSettings) window.Shown += (sender, e) => window.BeginInvoke(new Action(window.Manage));
                    timer.Tick += (sender, e) => { if (request.WaitOne(0)) window.Manage(); };
                    timer.Start();
                    Application.Run(window);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(Message(ex), "生图渠道面板", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1;
            }
        }
        return 0;
    }
}
