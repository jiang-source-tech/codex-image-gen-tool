# 生图渠道

Windows 上的 Codex 插件。可以添加兼容 OpenAI Images API 的生图服务、保存常用模型，并在 Codex 聊天里切换模型和生成图片。

## 安装

在 Windows PowerShell 中运行以下命令，然后重新打开 Codex 聊天。

```powershell
codex plugin marketplace add https://github.com/jiang-source-tech/codex-image-gen-tool.git
codex plugin add image-channels@image-channels-local
```

在 Codex 聊天里选择「生图渠道」，输入「打开生图渠道设置」。在 Windows 设置窗口中填入服务的 Base URL 和 API Key，选择或手动填写模型 ID，再保存渠道。Base URL 应包含服务要求的路径前缀，例如 `https://api.openai.com/v1`。API Key 由 Windows 为当前用户加密后保存在本机。

- 设置默认模型时，可以说「打开生图模型选择器」。
- 用当前模型出图时，可以说「生成一张水墨山景」。
- 为本次出图选择模型时，可以说「帮我生成一张水墨山景，先让我选择模型」。

## 从源码构建

仓库包含可运行的 Windows 插件。修改 `src/` 里的 C# 源码后，在仓库根目录执行下方命令，会重新生成 `plugins/image-channels/bin/ImageChannels.exe`。构建使用 Windows 自带的 .NET Framework C# 编译器。

```powershell
.\build.cmd
```
