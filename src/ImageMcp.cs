using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

public sealed class ImageMcp
{
    private readonly ChannelStore store;
    private readonly StreamWriter output;
    private readonly object outputLock = new object();
    private readonly ConcurrentDictionary<object, CancellationTokenSource> calls =
        new ConcurrentDictionary<object, CancellationTokenSource>();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<Dictionary<string, object>>> pending =
        new ConcurrentDictionary<string, TaskCompletionSource<Dictionary<string, object>>>();
    private bool supportsForms;
    private int nextRequestId;

    private ImageMcp(ChannelStore store, StreamWriter output)
    {
        this.store = store;
        this.output = output;
    }

    public static int Run(ChannelStore store)
    {
        using (var input = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8))
        using (var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true })
            new ImageMcp(store, output).Read(input);
        return 0;
    }

    private void Read(StreamReader input)
    {
        var json = new JavaScriptSerializer();
        var running = new List<Task>();
        string line;
        while ((line = input.ReadLine()) != null)
        {
            Dictionary<string, object> request;
            try { request = json.Deserialize<Dictionary<string, object>>(line); }
            catch (ArgumentException) { Send(Error(null, -32700, "Invalid JSON")); continue; }
            catch (InvalidOperationException) { Send(Error(null, -32700, "Invalid JSON")); continue; }
            if (request == null) { Send(Error(null, -32600, "Invalid request")); continue; }
            var method = StringField(request, "method");
            object id;
            if (!request.TryGetValue("id", out id))
            {
                var args = ObjectField(request, "params");
                CancellationTokenSource active;
                if (method == "notifications/cancelled" && args != null && args.TryGetValue("requestId", out id)
                    && id != null && calls.TryGetValue(id, out active))
                {
                    try { active.Cancel(); }
                    catch (ObjectDisposedException) { } // The call just completed.
                }
                continue;
            }
            if (method == null)
            {
                TaskCompletionSource<Dictionary<string, object>> completion;
                if (id is string && pending.TryRemove((string)id, out completion)) completion.SetResult(request);
                continue;
            }
            if (method == "tools/call")
            {
                running.RemoveAll(task => task.IsCompleted);
                running.Add(RunCall(id, ObjectField(request, "params")));
            }
            else Send(Handle(id, method, ObjectField(request, "params")));
        }
        foreach (var completion in pending.Values) completion.TrySetCanceled();
        Task.WaitAll(running.ToArray());
    }

    private async Task RunCall(object id, Dictionary<string, object> parameters)
    {
        using (var source = new CancellationTokenSource(TimeSpan.FromSeconds(430)))
        {
            if (id == null || !calls.TryAdd(id, source)) { Send(Error(id, -32600, "Invalid call id")); return; }
            try { await Task.Run(() => Send(Handle(id, "tools/call", parameters, source.Token))); }
            finally { CancellationTokenSource ignored; calls.TryRemove(id, out ignored); }
        }
    }

    private void Send(object message)
    {
        lock (outputLock) output.WriteLine(new JavaScriptSerializer().Serialize(message));
    }

    private object Handle(object id, string method, Dictionary<string, object> parameters,
        CancellationToken token = default(CancellationToken))
    {
        object result;
        switch (method)
        {
            case "initialize":
                var version = StringField(parameters, "protocolVersion");
                var client = ObjectField(parameters, "capabilities");
                var elicitation = ObjectField(client, "elicitation");
                supportsForms = elicitation != null &&
                    (elicitation.ContainsKey("form") || elicitation.Count == 0);
                result = new
                {
                    protocolVersion = version == "2024-11-05" || version == "2025-03-26" || version == "2025-06-18"
                        ? version : "2025-11-25",
                    capabilities = new { tools = new { } },
                    serverInfo = new { name = "image-channels", version = "1.5.0" }
                };
                break;
            case "ping":
                result = new { };
                break;
            case "tools/list":
                result = new { tools = new[] {
                    Tool("open_channel_settings", "打开 Windows 生图渠道面板，在界面添加、编辑或切换 Base URL、模型和 API Key。",
                        new Dictionary<string, object>()),
                    Tool("list_channels", "列出已保存的生图渠道、模型及当前渠道。",
                        new Dictionary<string, object>()),
                    Tool("choose_image_model", "在 Codex 聊天里打开生图模型选择表单。用户确认后，将所选渠道和模型设为默认。此工具不发起生图。",
                        new Dictionary<string, object> {
                            { "channel", Text("可选。限定在已保存的某个渠道里选择模型。") }
                        }),
                    Tool("generate_image", "生成 PNG。默认从当前渠道开始，渠道故障时依次尝试其他已保存的可用渠道，返回实际渠道及尝试顺序。",
                        new Dictionary<string, object> {
                            { "prompt", Text("用户的生图提示词。") },
                            { "reference_path", Text("PNG 或 JPEG 参考图绝对路径。自动切换时也会把同一张图发给备用渠道。") },
                            { "allow_fallback", new { type = "boolean", description = "允许将提示词和参考图发送到备用渠道。默认开启；指定渠道或选模时默认关闭。设为 false 限定单渠道。" } },
                            { "choose_reference", new { type = "boolean", description = "打开 Windows 文件选择器，让用户选择本次参考图。与 reference_path 二选一。" } },
                            { "output_path", Text("现有输出目录中的绝对 Windows 文件路径，必须以 .png 结尾且文件尚不存在。") },
                            { "channel", Text("可选。面板中已保存的渠道名。") },
                            { "model", Text("可选。所选渠道已保存的模型 ID。留空时使用该渠道上次选中的模型。") },
                            { "choose_model", new { type = "boolean", description = "设为 true，在本次出图前让用户在 Codex 聊天里点选渠道和模型。仅用于本次出图。" } },
                            { "size", Text("可选。渠道支持的尺寸，例如 1024x1024。留空时使用渠道默认值。") }
                        },
                        "prompt", "output_path")
                } };
                break;
            case "tools/call":
                try { result = Call(StringField(parameters, "name"), ObjectField(parameters, "arguments"), token); }
                catch (Exception error) { result = TextResult(Program.Message(error), true); }
                break;
            default:
                return Error(id, -32601, "Unknown method");
        }
        return new { jsonrpc = "2.0", id = id, result = result };
    }

    private object Call(string tool, Dictionary<string, object> arguments, CancellationToken token)
    {
        var json = new JavaScriptSerializer();
        var channel = StringField(arguments, "channel");
        switch (tool)
        {
            case "open_channel_settings":
                using (Process.Start(new ProcessStartInfo(Application.ExecutablePath, "--settings") { UseShellExecute = true })) { }
                return TextResult("已请求打开 Windows 的「管理生图渠道」窗口。", false);
            case "list_channels":
                var settings = store.Load();
                return TextResult(json.Serialize(new
                {
                    active = settings.Active,
                    channels = settings.Channels.Select(item =>
                        new { name = item.Name, model = item.Model, models = item.ModelIds() })
                }), false);
            case "choose_image_model":
                var choice = PickModel(channel);
                if (choice == null) return Cancelled();
                var current = store.Load();
                var saved = current.Channels.Find(item => item.Name == choice.Name);
                if (saved == null || !saved.ModelIds().Contains(choice.Model, StringComparer.Ordinal))
                    return TextResult("渠道或模型已被改动，请重新选择。", true);
                current.Active = saved.Name;
                saved.Model = choice.Model;
                store.Save(current);
                return TextResult(json.Serialize(new { channel = saved.Name, model = saved.Model }), false);
            case "generate_image":
                var output = StringField(arguments, "output_path");
                if (string.IsNullOrWhiteSpace(output) || !IsAbsoluteWindowsPath(output) ||
                    !string.Equals(Path.GetExtension(output), ".png", StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException("请提供以 .png 结尾的绝对 Windows 文件路径。");
                output = Path.GetFullPath(output);
                var prompt = StringField(arguments, "prompt");
                if (string.IsNullOrWhiteSpace(prompt)) throw new ArgumentException("请填写提示词。");
                var model = StringField(arguments, "model");
                object choose;
                if (arguments != null && arguments.TryGetValue("choose_model", out choose) && object.Equals(choose, true))
                {
                    var picked = PickModel(channel);
                    if (picked == null) return Cancelled();
                    channel = picked.Name;
                    model = picked.Model;
                }
                ReferenceImage reference = null;
                if (arguments.ContainsKey("reference_path"))
                {
                    var path = StringField(arguments, "reference_path");
                    if (string.IsNullOrWhiteSpace(path) || !IsAbsoluteWindowsPath(path))
                        throw new ArgumentException("请提供参考图的绝对路径。");
                    reference = ReferenceImage.Load(path);
                }
                if (arguments.TryGetValue("choose_reference", out choose) && object.Equals(choose, true))
                {
                    if (reference != null) throw new ArgumentException("请只使用一种参考图选择方式。");
                    var picker = new Task<ReferenceImage>(() => ReferenceImage.Pick(null));
                    var thread = new Thread(() => picker.RunSynchronously());
                    thread.SetApartmentState(ApartmentState.STA);
                    thread.Start();
                    reference = picker.GetAwaiter().GetResult();
                    if (reference == null) return Cancelled();
                }
                var fallback = string.IsNullOrWhiteSpace(channel);
                object option;
                if (arguments.TryGetValue("allow_fallback", out option))
                {
                    if (!(option is bool)) throw new ArgumentException("allow_fallback 必须是布尔值。");
                    fallback = (bool)option;
                }
                var generated = Program.GenerateToFile(store, channel, prompt, output, StringField(arguments, "size"),
                    model, reference, fallback, token);
                return TextResult(json.Serialize(generated), false);
            default:
                throw new ArgumentException("找不到工具：" + tool);
        }
    }

    private Channel PickModel(string channelName)
    {
        var settings = store.Load();
        var available = settings.Channels.Where(channel => channel.ModelIds().Count > 0).ToList();
        if (available.Count == 0)
            throw new InvalidOperationException("还没有可用的生图模型。请先打开管理渠道，保存渠道和模型。");
        if (!supportsForms)
            throw new InvalidOperationException("这个 Codex 客户端未开启聊天内表单。可以在本地工作台选模，或在聊天中指定渠道和模型。");
        // One list keeps both selections in the same Codex form.
        if (!string.IsNullOrWhiteSpace(channelName))
        {
            available = available.Where(channel =>
                string.Equals(channel.Name, channelName, StringComparison.OrdinalIgnoreCase)).ToList();
            if (available.Count == 0) throw new ArgumentException("找不到生图渠道「" + channelName + "」。");
        }
        var choices = available.SelectMany(channel => channel.ModelIds().Select(model =>
            new Channel { Name = channel.Name, Model = model })).ToList();
        var options = choices.Select((choice, index) => new Dictionary<string, string> {
            { "const", index.ToString(System.Globalization.CultureInfo.InvariantCulture) },
            { "title", choice.Name + " / " + choice.Model }
        }).ToArray();
        var preferredChannel = available.Find(channel => channel.Name == settings.Active) ?? available[0];
        var preferred = choices.FindIndex(choice => choice.Name == preferredChannel.Name && choice.Model == preferredChannel.Model);
        var schema = new Dictionary<string, object> {
            { "type", "string" }, { "title", "生图渠道 / 模型" },
            { "oneOf", options }, { "default", options[Math.Max(0, preferred)]["const"] }
        };
        var answer = Ask(schema);
        if (answer == null) return null;
        int selected;
        if (!int.TryParse(answer, out selected) || selected < 0 || selected >= choices.Count)
            throw new InvalidOperationException("没有收到有效的模型选择，请重试。");
        return choices[selected];
    }

    private string Ask(Dictionary<string, object> schema)
    {
        var id = "image-model-" + Interlocked.Increment(ref nextRequestId);
        var completion = new TaskCompletionSource<Dictionary<string, object>>();
        pending.TryAdd(id, completion);
        try
        {
            Send(new
            {
                jsonrpc = "2.0", id = id, method = "elicitation/create",
                @params = new { mode = "form", message = "选择生图渠道和模型",
                    requestedSchema = new { type = "object", properties = new { selection = schema },
                        required = new[] { "selection" } } }
            });
            if (!completion.Task.Wait(TimeSpan.FromMinutes(2)))
                throw new TimeoutException("等待模型选择超时，请重新打开选择表单。");
            var response = completion.Task.Result;
            if (response.ContainsKey("error"))
                throw new InvalidOperationException("Codex 无法打开聊天内的模型选择表单。可以在聊天中指定渠道和模型。");
            var result = ObjectField(response, "result");
            if (StringField(result, "action") != "accept") return null;
            var answer = StringField(ObjectField(result, "content"), "selection");
            if (answer == null) throw new InvalidOperationException("请选择一个生图模型。");
            return answer;
        }
        finally { pending.TryRemove(id, out completion); }
    }

    private static object Cancelled() { return TextResult("已取消选择。", false); }

    private static bool IsAbsoluteWindowsPath(string path)
    {
        return (path.Length >= 3 && path[1] == ':' && (path[2] == '\\' || path[2] == '/'))
            || path.StartsWith(@"\\", StringComparison.Ordinal);
    }

    private static object Text(string description) { return new { type = "string", description = description }; }

    private static object Tool(string name, string description, Dictionary<string, object> properties, params string[] required)
    {
        return new { name = name, description = description, inputSchema = new { type = "object", properties = properties,
            required = required, additionalProperties = false } };
    }

    private static object TextResult(string text, bool isError)
    {
        return new { isError = isError, content = new[] { new { type = "text", text = text } } };
    }

    private static object Error(object id, int code, string message)
    {
        return new { jsonrpc = "2.0", id = id, error = new { code = code, message = message } };
    }

    private static Dictionary<string, object> ObjectField(Dictionary<string, object> values, string name)
    {
        object value;
        return values != null && values.TryGetValue(name, out value) ? value as Dictionary<string, object> : null;
    }

    private static string StringField(Dictionary<string, object> values, string name)
    {
        object value;
        return values != null && values.TryGetValue(name, out value) ? value as string : null;
    }
}
