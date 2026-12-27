using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

public class WorkbenchForm : Form
{
    protected static readonly Color Ink = Color.FromArgb(25, 46, 49);
    protected static readonly Color Muted = Color.FromArgb(72, 101, 101);
    protected static readonly Color Paper = Color.FromArgb(244, 249, 247);
    protected static readonly Color Edge = Color.FromArgb(215, 230, 224);
    protected static readonly Color Accent = Color.FromArgb(13, 101, 88);

    protected WorkbenchForm(string title, int width, int height)
    {
        Text = title;
        Font = new Font("Microsoft YaHei UI", 10F);
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(width, height);
        BackColor = Paper;
        ForeColor = Ink;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
    }

    protected T Place<T>(T control, int x, int y, int width, int height) where T : Control
    {
        control.SetBounds(x, y, width, height);
        Controls.Add(control);
        return control;
    }

    protected Label LabelAt(string text, int x, int y, int width, int height)
    {
        return Place(new Label { Text = text, ForeColor = Muted }, x, y, width, height);
    }

    protected Button ButtonAt(string text, int x, int y, int width, bool primary = false)
    {
        var button = new Button { Text = text, FlatStyle = FlatStyle.Flat,
            BackColor = primary ? Accent : Color.White,
            ForeColor = primary ? Color.White : Ink, UseVisualStyleBackColor = false };
        button.FlatAppearance.BorderColor = primary ? Accent : Edge;
        return Place(button, x, y, width, 34);
    }

    protected static void AddOptions(ComboBox combo, IEnumerable<string> options, string selected)
    {
        combo.Items.Clear();
        combo.Items.AddRange(options.Cast<object>().ToArray());
        combo.SelectedItem = selected;
        if (combo.SelectedIndex < 0 && combo.Items.Count > 0) combo.SelectedIndex = 0;
    }
}

public sealed class ImageWindow : WorkbenchForm
{
    private readonly ChannelStore store;
    private ChannelSettings settings;
    private readonly ComboBox channels = new ComboBox { Name = "channels", DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly ComboBox models = new ComboBox { Name = "models", DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly TextBox prompt = new TextBox { Name = "prompt", Multiline = true, ScrollBars = ScrollBars.Vertical };
    private readonly PictureBox preview = new PictureBox { BackColor = Edge, SizeMode = PictureBoxSizeMode.Zoom };
    private readonly Label status;
    private readonly Label caption;
    private readonly Button manage, generate, export, pick, remove;
    private readonly CheckBox fallback = new CheckBox { Text = "故障时将提示词和参考图交给备用渠道", Checked = true, AutoSize = true };
    private readonly System.Threading.CancellationTokenSource lifetime = new System.Threading.CancellationTokenSource();
    private readonly PictureBox thumbnail = new PictureBox { BackColor = Edge, SizeMode = PictureBoxSizeMode.Zoom };
    private ReferenceImage reference;
    private bool loading, busy;
    private ChannelManager manager;
    private Channel Current { get { return channels.SelectedItem as Channel; } }

    public ImageWindow(ChannelStore store) : base("生图工作台", 900, 622)
    {
        this.store = store;
        Place(new Label { Text = "生图工作台", Font = new Font(Font.FontFamily, 25F, FontStyle.Bold) }, 24, 12, 315, 50);
        Place(fallback, 336, 26, 535, 28);
        manage = ButtonAt("管理渠道", 753, 79, 122);
        LabelAt("渠道", 25, 61, 110, 21);
        Place(channels, 25, 86, 242, 30);
        LabelAt("模型", 284, 61, 110, 21);
        Place(models, 284, 86, 451, 30);
        Place(new Panel { BackColor = Edge }, 25, 133, 850, 1);
        LabelAt("提示词", 25, 153, 288, 22);
        Place(prompt, 25, 180, 287, 224);
        Place(thumbnail, 25, 421, 78, 78);
        LabelAt("参考图（可选）", 115, 425, 197, 24);
        pick = ButtonAt("选择参考图", 115, 461, 116);
        remove = ButtonAt("移除", 240, 461, 72);
        pick.Click += (sender, args) =>
        {
            try
            {
                var selected = ReferenceImage.Pick(this);
                if (selected != null) SetReference(selected);
            }
            catch (Exception error) { status.Text = Program.Message(error); }
        };
        remove.Click += (sender, args) => SetReference(null);
        generate = ButtonAt("生成图片", 25, 513, 287, true);
        status = LabelAt("", 25, 558, 287, 55);
        caption = LabelAt("预览", 336, 153, 537, 24);
        Place(preview, 336, 180, 539, 367);
        preview.Paint += (sender, args) =>
        {
            if (preview.Image == null)
                TextRenderer.DrawText(args.Graphics, "生成后的图片会显示在这里", Font, preview.ClientRectangle, Muted,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        };
        export = ButtonAt("另存 PNG", 750, 558, 125);

        channels.SelectedIndexChanged += (sender, args) => ChangeChannel();
        models.SelectedIndexChanged += (sender, args) => ChangeModel();
        prompt.TextChanged += (sender, args) => UpdateButtons();
        manage.Click += (sender, args) => Manage();
        generate.Click += async (sender, args) => await Generate();
        export.Click += (sender, args) => Export();
        Activated += (sender, args) =>
        {
            if (manager != null || busy) return;
            try { Reload(); }
            catch (Exception error) { status.Text = Program.Message(error); }
        };
        FormClosed += (sender, args) =>
        {
            lifetime.Cancel();
            lifetime.Dispose();
            if (preview.Image != null) preview.Image.Dispose();
            if (thumbnail.Image != null) thumbnail.Image.Dispose();
        };
        Reload();
    }

    public void Manage()
    {
        if (manager != null) { manager.Activate(); return; }
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
        if (busy) return;
        using (manager = new ChannelManager(store)) manager.ShowDialog(this);
        manager = null;
        Reload();
    }

    private void Reload()
    {
        settings = store.Load();
        loading = true;
        channels.Items.Clear();
        channels.Items.AddRange(settings.Channels.Cast<object>().ToArray());
        channels.SelectedItem = settings.Channels.Find(channel => channel.Name == settings.Active)
            ?? settings.Channels.FirstOrDefault();
        ShowModels();
        loading = false;
        status.Text = Current == null ? "先点「管理渠道」，添加一个可用渠道。" : "";
        UpdateButtons();
    }

    private void ShowModels()
    {
        var channel = Current;
        AddOptions(models, channel == null ? new List<string>() : channel.ModelIds(),
            channel == null ? null : channel.Model);
    }

    private void ChangeChannel()
    {
        if (loading || Current == null) return;
        loading = true;
        ShowModels();
        loading = false;
        PersistChoice();
    }

    private void ChangeModel()
    {
        if (!loading && Current != null && models.SelectedItem != null) PersistChoice();
    }

    private void PersistChoice()
    {
        try
        {
            var channel = Current;
            settings.Active = channel.Name;
            channel.Model = models.SelectedItem as string;
            store.Save(settings);
            status.Text = "";
        }
        catch (Exception error)
        {
            Reload();
            status.Text = Program.Message(error);
        }
        UpdateButtons();
    }

    private void SetReference(ReferenceImage selected)
    {
        Image next = null;
        if (selected != null)
        {
            using (var stream = new System.IO.MemoryStream(selected.Bytes))
            using (var image = Image.FromStream(stream))
            {
                var scale = 156.0 / Math.Max(image.Width, image.Height);
                next = new Bitmap(image, Math.Max(1, (int)(image.Width * scale)), Math.Max(1, (int)(image.Height * scale)));
            }
        }
        var previous = thumbnail.Image;
        thumbnail.Image = next;
        if (previous != null) previous.Dispose();
        reference = selected;
        pick.Text = reference == null ? "选择参考图" : "更换参考图";
        generate.Text = reference == null ? "生成图片" : "使用参考图生成";
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        fallback.Enabled = !busy;
        pick.Enabled = !busy && (Current == null || Current.SupportsReferenceImages);
        remove.Enabled = !busy && reference != null;
        channels.Enabled = !busy && channels.Items.Count > 0;
        models.Enabled = !busy && models.Items.Count > 0;
        manage.Enabled = !busy;
        generate.Enabled = !busy && Current != null && Current.SupportsGeneration &&
            models.SelectedItem != null && !string.IsNullOrWhiteSpace(prompt.Text);
        export.Enabled = !busy && preview.Image != null;
        prompt.ReadOnly = busy;
    }

    private async Task Generate()
    {
        var channel = Current;
        busy = true;
        UpdateButtons();
        status.Text = "正在使用 " + channel.Model + " 生成…";
        try
        {
            var result = await Program.GenerateWithFallback(store, settings, channel, prompt.Text.Trim(),
                null, null, reference, fallback.Checked, lifetime.Token);
            var image = result.Image;
            if (IsDisposed) { image.Dispose(); return; }
            var previous = preview.Image;
            preview.Image = image;
            if (previous != null) previous.Dispose();
            caption.Text = result.Channel.Name + "  ·  " + result.Model + "  ·  " + image.Width + " × " + image.Height;
            status.Text = "生成完成：" + string.Join(" → ", result.Attempts);
        }
        catch (Exception error) { if (!IsDisposed) status.Text = Program.Message(error); }
        finally { busy = false; if (!IsDisposed) UpdateButtons(); }
    }

    private void Export()
    {
        using (var dialog = new SaveFileDialog { Filter = "PNG 图片 (*.png)|*.png",
            DefaultExt = "png", FileName = "image-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".png" })
        {
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            try { preview.Image.Save(dialog.FileName, ImageFormat.Png); status.Text = "图片已保存"; }
            catch (Exception error) { status.Text = Program.Message(error); }
        }
    }
}

public sealed class ChannelManager : WorkbenchForm
{
    private readonly ChannelStore store;
    private ChannelSettings settings;
    private Channel selected;
    private bool loading, fetching, dirty;
    private readonly ListBox list = new ListBox { Name = "savedChannels", IntegralHeight = false };
    private readonly TextBox name = new TextBox { Name = "channelName" };
    private readonly TextBox url = new TextBox { Name = "baseUrl" };
    private readonly TextBox key = new TextBox { Name = "apiKey", UseSystemPasswordChar = true };
    private readonly CheckedListBox options = new CheckedListBox
        { Name = "availableModels", CheckOnClick = true, IntegralHeight = false, HorizontalScrollbar = true };
    private readonly TextBox custom = new TextBox { Name = "customModel" };
    private readonly CheckBox supportsGeneration = new CheckBox { Text = "文生图", Checked = true, AutoSize = true };
    private readonly CheckBox supportsReference = new CheckBox { Text = "参考图", Checked = true, AutoSize = true };
    private readonly CheckBox supportsDiscovery = new CheckBox { Text = "读取模型列表", Checked = true, AutoSize = true };
    private readonly Label feedback, keyNote;
    private readonly Button add, openAi, fetch, addModel, save, remove, syncCodex, restoreCodex;

    public ChannelManager(ChannelStore store) : base("管理生图渠道", 795, 655)
    {
        this.store = store;
        settings = store.Load();
        StartPosition = FormStartPosition.CenterParent;
        LabelAt("已保存渠道", 23, 24, 156, 23);
        Place(list, 23, 54, 180, 465);
        add = ButtonAt("新增渠道", 23, 531, 180);
        LabelAt("渠道名称", 227, 23, 180, 23);
        Place(name, 227, 48, 376, 27);
        openAi = ButtonAt("OpenAI 预填", 627, 44, 143);
        LabelAt("Base URL", 227, 88, 130, 23);
        Place(url, 227, 113, 543, 27);
        LabelAt("API Key", 227, 152, 84, 23);
        keyNote = LabelAt("", 316, 152, 451, 23);
        Place(key, 227, 177, 543, 28);
        LabelAt("渠道能力", 227, 217, 90, 24);
        Place(supportsGeneration, 320, 216, 95, 25);
        Place(supportsReference, 420, 216, 90, 25);
        Place(supportsDiscovery, 515, 216, 130, 25);
        LabelAt("可用于出图的模型（勾选后加入下拉框）", 227, 246, 389, 24);
        fetch = ButtonAt("测试并读取模型", 627, 242, 143);
        Place(options, 227, 280, 543, 199);
        LabelAt("手动添加模型 ID", 227, 492, 395, 23);
        Place(custom, 227, 525, 390, 28);
        addModel = ButtonAt("添加模型", 627, 519, 143);
        feedback = LabelAt("", 227, 558, 543, 40);
        syncCodex = ButtonAt("同步到 Codex", 227, 605, 160);
        restoreCodex = ButtonAt("恢复 Codex", 395, 605, 105);
        save = ButtonAt("保存渠道", 627, 605, 143, true);
        remove = ButtonAt("删除渠道", 23, 572, 180);
        var close = ButtonAt("关闭", 509, 605, 107);
        CancelButton = close;

        list.SelectedIndexChanged += (sender, args) =>
        {
            if (loading) return;
            var next = list.SelectedItem as Channel;
            if (CanDiscard()) LoadFields(next, false);
            else
            {
                loading = true;
                list.SelectedItem = selected;
                loading = false;
            }
        };
        add.Click += (sender, args) => { if (CanDiscard()) LoadFields(null, false); };
        openAi.Click += (sender, args) => { if (CanDiscard()) LoadFields(null, true); };
        fetch.Click += async (sender, args) => await Fetch();
        addModel.Click += (sender, args) => AddManualModel();
        custom.KeyDown += (sender, args) =>
        {
            if (args.KeyCode != Keys.Enter) return;
            args.SuppressKeyPress = true;
            AddManualModel();
        };
        save.Click += (sender, args) => Save();
        syncCodex.Click += (sender, args) => SyncCodex();
        restoreCodex.Click += (sender, args) => RestoreCodex();
        remove.Click += (sender, args) => Remove();
        close.Click += (sender, args) => Close();
        FormClosing += (sender, args) => { if (!CanDiscard()) args.Cancel = true; };
        foreach (var text in new[] { name, url, key }) text.TextChanged += (sender, args) => MarkDirty();
        foreach (var capability in new[] { supportsGeneration, supportsReference, supportsDiscovery })
            capability.CheckedChanged += (sender, args) => MarkDirty();
        supportsDiscovery.CheckedChanged += (sender, args) => fetch.Enabled = !fetching && supportsDiscovery.Checked;
        options.ItemCheck += (sender, args) => MarkDirty();
        ReloadList(settings.Channels.Find(channel => channel.Name == settings.Active) ?? settings.Channels.FirstOrDefault());
    }

    private void ReloadList(Channel active)
    {
        loading = true;
        list.Items.Clear();
        list.Items.AddRange(settings.Channels.Cast<object>().ToArray());
        LoadFields(active, false);
    }

    private void LoadFields(Channel channel, bool preset)
    {
        loading = true;
        selected = channel;
        list.SelectedItem = channel;
        name.Text = channel != null ? channel.Name : (preset ? "OpenAI" : "");
        url.Text = channel != null ? channel.BaseUrl : (preset ? "https://api.openai.com/v1" : "");
        key.Clear();
        keyNote.Text = channel == null ? "" : "已加密保存，留空沿用";
        options.Items.Clear();
        if (channel != null)
            foreach (var id in channel.ModelIds()) options.Items.Add(id, true);
        custom.Clear();
        supportsGeneration.Checked = channel == null || channel.SupportsGeneration;
        supportsReference.Checked = channel == null || channel.SupportsReferenceImages;
        supportsDiscovery.Checked = channel == null || channel.SupportsModelDiscovery;
        feedback.Text = "可读取渠道模型，也可以手动添加供应商提供的模型 ID。";
        loading = false;
        dirty = preset;
        remove.Enabled = channel != null;
        if (preset) key.Select();
    }

    private void MarkDirty() { if (!loading) dirty = true; }

    private bool CanDiscard()
    {
        if (fetching) { feedback.Text = "正在读取模型，请等这次请求结束。"; return false; }
        return !dirty || MessageBox.Show(this, "放弃此渠道未保存的修改？", Text, MessageBoxButtons.YesNo,
            MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
    }

    private string SavedKey(string baseUrl)
    {
        if (!string.IsNullOrWhiteSpace(key.Text)) return key.Text.Trim();
        if (selected == null) throw new ArgumentException("请填写 API Key。");
        if (ImageApi.Endpoint(selected.BaseUrl).GetLeftPart(UriPartial.Authority) !=
            ImageApi.Endpoint(baseUrl).GetLeftPart(UriPartial.Authority))
            throw new ArgumentException("地址的服务器已变更，请填写新地址的 API Key。");
        return ChannelStore.Unprotect(selected.EncryptedKey);
    }

    private async Task Fetch()
    {
        try
        {
            if (!supportsDiscovery.Checked)
                throw new InvalidOperationException("请先启用「读取模型列表」，或手动添加模型 ID。");
            var baseUrl = url.Text.Trim();
            ImageApi.Endpoint(baseUrl);
            var apiKey = SavedKey(baseUrl);
            SetFetching(true);
            feedback.Text = "正在读取渠道的模型列表…";
            var found = await ImageApi.ListModels(baseUrl, apiKey);
            var checkedIds = options.CheckedItems.Cast<string>().ToArray();
            var currentChoice = options.SelectedItem as string;
            loading = true;
            options.Items.Clear();
            foreach (var id in checkedIds.Concat(found).Distinct(StringComparer.Ordinal))
                options.Items.Add(id, checkedIds.Contains(id, StringComparer.Ordinal));
            options.SelectedItem = currentChoice;
            loading = false;
            feedback.Text = found.Length == 0 ? "渠道可连接，但返回的模型列表为空。可以手动添加。"
                : "读到 " + found.Length + " 个模型。勾选生图用的模型，再保存。";
        }
        catch (Exception error) { feedback.Text = Program.Message(error) + " 可以手动添加模型。"; }
        finally { SetFetching(false); }
    }

    private void SetFetching(bool value)
    {
        fetching = value;
        foreach (var control in new Control[] { list, name, url, key, options, custom, add, openAi, fetch, addModel, save, syncCodex, restoreCodex })
            control.Enabled = !value;
        fetch.Enabled = !value && supportsDiscovery.Checked;
        remove.Enabled = !value && selected != null;
    }

    private void AddManualModel()
    {
        var id = custom.Text.Trim();
        if (id.Length == 0) { feedback.Text = "先输入模型 ID。"; custom.Focus(); return; }
        var i = options.Items.IndexOf(id);
        if (i < 0) i = options.Items.Add(id, true);
        else options.SetItemChecked(i, true);
        options.SelectedIndex = i;
        custom.Clear();
        dirty = true;
        feedback.Text = "模型已勾选，保存后可在主窗口选择。";
    }

    private bool Save()
    {
        try
        {
            var updated = new Channel { Name = name.Text.Trim(), BaseUrl = url.Text.Trim() };
            updated.SupportsGeneration = supportsGeneration.Checked;
            updated.SupportsReferenceImages = supportsReference.Checked;
            updated.SupportsModelDiscovery = supportsDiscovery.Checked;
            if (updated.Name.Length == 0) throw new ArgumentException("请填写渠道名称。");
            if (settings.Channels.Any(channel => channel != selected &&
                string.Equals(channel.Name, updated.Name, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException("渠道名已存在，请换一个名字。");
            ImageApi.Endpoint(updated.BaseUrl);
            var apiKey = SavedKey(updated.BaseUrl);
            updated.Models = options.CheckedItems.Cast<string>().ToList();
            if (updated.Models.Count == 0) throw new ArgumentException("请至少勾选或手动添加一个模型。");
            updated.Model = selected != null && updated.Models.Contains(selected.Model) ? selected.Model : updated.Models[0];
            updated.EncryptedKey = string.IsNullOrWhiteSpace(key.Text) ? selected.EncryptedKey : ChannelStore.Protect(apiKey);
            var items = new List<Channel>(settings.Channels);
            if (selected == null) items.Add(updated);
            else items[items.IndexOf(selected)] = updated;
            var active = selected == null || settings.Active == null || selected.Name == settings.Active
                ? updated.Name : settings.Active;
            Commit(items, active, updated);
            feedback.Text = "已保存 " + updated.Name + "。回到工作台即可选择。";
            return true;
        }
        catch (Exception error) { feedback.Text = Program.Message(error); return false; }
    }

    private void SyncCodex()
    {
        try
        {
            if (dirty && !Save()) return;
            var baseUrl = url.Text.Trim();
            var apiKey = SavedKey(baseUrl);
            if (MessageBox.Show(this,
                "这会把 Base URL 和 API Key 写入 Codex 的 OpenAI 生图配置，保留当前模型 provider。\r\n" +
                "普通聊天仍使用当前 provider。现在同步吗？",
                "同步到 Codex", MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            ImageApi.Endpoint(baseUrl);
            CodexConfig.SyncOpenAi(baseUrl, apiKey);
            feedback.Text = "已同步 OpenAI 生图配置，当前模型 provider 未更改。请重启 Codex 后生效。";
        }
        catch (Exception error) { feedback.Text = Program.Message(error); }
    }

    private void RestoreCodex()
    {
        if (MessageBox.Show(this,
            "这会用上一次备份覆盖 Codex 的 config.toml 和 auth.json。现在恢复吗？",
            "恢复 Codex", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        try
        {
            CodexConfig.RestoreBackup();
            feedback.Text = "已恢复上次 Codex 配置。请重启 Codex 后生效。";
        }
        catch (Exception error) { feedback.Text = Program.Message(error); }
    }

    private void Remove()
    {
        if (MessageBox.Show(this, "删除「" + selected.Name + "」及它的密钥？", Text, MessageBoxButtons.YesNo,
            MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        var items = settings.Channels.Where(channel => channel != selected).ToList();
        var next = items.FirstOrDefault();
        var active = settings.Active == selected.Name ? (next == null ? null : next.Name) : settings.Active;
        try { Commit(items, active, items.Find(channel => channel.Name == active)); }
        catch (Exception error) { feedback.Text = Program.Message(error); }
    }

    private void Commit(List<Channel> items, string active, Channel item)
    {
        var updated = new ChannelSettings { Channels = items, Active = active };
        store.Save(updated);
        settings = updated;
        ReloadList(item);
    }
}
