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

## 生图路由

安装本插件后，普通的「生图」「生成图片」「画一张」请求会优先使用插件里保存的渠道和模型。插件不能修改 Codex 内置 `imagegen` 技能的配置，也不能关闭内置工具；如果你明确要求使用内置 `imagegen`，Codex 仍可以按你的要求使用它。

在「管理渠道」里点击「同步到 Codex」，插件会先保存当前未保存的渠道修改，再把当前渠道的 Base URL 和 API Key 写入 Codex 的 OpenAI provider，并将当前 provider 切换为 `openai`。这会同时影响 Codex 的普通模型请求和内置 `imagegen`。同步前会覆盖保存一份 `config.toml.bak` 和 `auth.json.bak`；两个文件写入失败时会回滚，完成后需要重启 Codex。

「恢复 Codex」会用上一次 `.bak` 备份恢复 `config.toml` 和 `auth.json`。恢复完成后需要重启 Codex。

## 使用参考图

在聊天里说「让我选一张参考图，保留构图，改成水彩画」，然后在弹出的窗口里选择一张 PNG 或 JPEG。也可以直接在消息里指定本机图片的完整路径。取消选图就会停止本次生成。

在 Windows 生图工作台，点击提示词下方的「选择参考图」。确认缩略图后，点击「使用参考图生成」。工作台会保留这张图，直到你更换、移除或关闭窗口。

生成时，插件会把参考图原文件和提示词发送给当前渠道。渠道和模型需要支持 `/images/edits`。移除参考图后，插件会恢复使用 `/images/generations`。

## 从源码构建

仓库包含可运行的 Windows 插件。修改 `src/` 里的 C# 源码后，在仓库根目录执行下方命令，会重新生成 `plugins/image-channels/bin/ImageChannels.exe`。构建使用 Windows 自带的 .NET Framework C# 编译器。

```powershell
.\build.cmd
```
