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
        throw new InvalidOperationException("渠道返回 HTTP " + (int)response.StatusCode + "。 " + message);
    }

    public static async Task<Bitmap> Generate(Channel channel, string prompt, string size = null, ReferenceImage reference = null)
    {
        if (string.IsNullOrWhiteSpace(prompt)) throw new ArgumentException("请填写提示词。");
        if (!channel.SupportsGeneration) throw new InvalidOperationException("此渠道未启用文生图。");
        if (reference != null && !channel.SupportsReferenceImages)
            throw new InvalidOperationException("此渠道未启用参考图生图。");
        string key = ChannelStore.Unprotect(channel.EncryptedKey);
        var json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        var endpoint = Endpoint(channel.BaseUrl);
        if (reference != null) endpoint = new Uri(endpoint, "edits");
        using (var request = new HttpRequestMessage(HttpMethod.Post, endpoint))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            var payload = new Dictionary<string, string> { { "model", channel.Model }, { "prompt", prompt } };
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
            using (var response = await Generation.SendAsync(request).ConfigureAwait(false))
            {
                var text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                EnsureSuccess(response, text, key, json);
                var images = json.Deserialize<ImageResponse>(text);
                var item = images == null || images.data == null ? null : images.data.FirstOrDefault();
                if (item == null) throw new InvalidOperationException("渠道没有返回图片。");
                byte[] bytes;
                Uri downloadUrl;
                if (!string.IsNullOrWhiteSpace(item.b64_json))
                    bytes = Convert.FromBase64String(item.b64_json);
                else if (Uri.TryCreate(item.url, UriKind.Absolute, out downloadUrl) &&
                    (downloadUrl.Scheme == "https" || (downloadUrl.Scheme == "http" && downloadUrl.IsLoopback)) &&
                    string.IsNullOrEmpty(downloadUrl.UserInfo))
                    bytes = await Downloads.GetByteArrayAsync(downloadUrl).ConfigureAwait(false);
                else throw new InvalidOperationException("渠道需要返回 data[0].b64_json 或 data[0].url。");

                using (var stream = new MemoryStream(bytes))
                {
                    try
                    {
                        using (var image = Image.FromStream(stream, true, true))
                            return new Bitmap(image);
                    }
                    catch (ArgumentException)
                    {
                        throw new InvalidOperationException("无法预览返回的图片，请让渠道返回 PNG 或 JPEG。");
                    }
                }
            }
        }
    }

    public class ImageResponse { public List<ImageEntry> data { get; set; } }
    public class ImageEntry { public string b64_json { get; set; } public string url { get; set; } }
    public class ErrorResponse { public ErrorEntry error { get; set; } }
    public class ErrorEntry { public string message { get; set; } }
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
        if (error is TaskCanceledException) return "渠道响应超时。";
        if (error is CryptographicException) return "当前 Windows 用户无法解密该密钥，请重新填写并保存。";
        return error.Message;
    }

    public static void GenerateFromArgs(ChannelStore store, string[] args)
    {
        if (args.Length != 4 || args[0] != "--generate")
            throw new ArgumentException("用法：ImageChannels.exe --generate <渠道名；- 使用当前渠道> <UTF-8 提示词文件> <PNG 输出路径>");
        GenerateToFile(store, args[1] == "-" ? null : args[1], File.ReadAllText(args[2], Encoding.UTF8), args[3]);
    }

    public static Channel GenerateToFile(ChannelStore store, string channelName, string prompt, string output,
        string size = null, string model = null, ReferenceImage reference = null)
    {
        var settings = store.Load();
        var requested = string.IsNullOrWhiteSpace(channelName) ? settings.Active : channelName;
        var channel = settings.Channels.Find(item => string.Equals(item.Name, requested, StringComparison.OrdinalIgnoreCase));
        if (channel == null) throw new ArgumentException(string.IsNullOrWhiteSpace(requested)
            ? "还没有配置当前渠道，请打开生图渠道面板保存一个渠道。"
            : "找不到渠道「" + requested + "」。请从已保存的渠道中选择。");
        if (!string.IsNullOrWhiteSpace(model))
        {
            if (!channel.ModelIds().Contains(model, StringComparer.Ordinal))
                throw new ArgumentException("渠道「" + channel.Name + "」没有保存模型「" + model + "」。请先在管理渠道中添加它。");
            channel.Model = model;
        }
        if (!Directory.Exists(Path.GetDirectoryName(Path.GetFullPath(output))))
            throw new DirectoryNotFoundException("输出目录不存在，请先创建目录。");
        if (File.Exists(output)) throw new IOException("输出文件已存在。请选择一个新文件名。");
        using (var image = ImageApi.Generate(channel, prompt, size, reference).GetAwaiter().GetResult())
        using (var file = new FileStream(output, FileMode.CreateNew, FileAccess.Write))
            image.Save(file, ImageFormat.Png);
        return channel;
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
