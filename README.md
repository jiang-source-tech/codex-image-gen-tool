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

在「管理渠道」里点击「同步到 Codex」，插件会先保存当前未保存的渠道修改，再把当前渠道的 Base URL 和 API Key 写入 Codex 的 OpenAI 生图配置；不会切换当前 `model_provider`，因此普通模型请求继续使用原有 provider（例如 Codex++ 聚合网关）。同步前会覆盖保存一份 `config.toml.bak` 和 `auth.json.bak`；两个文件写入失败时会回滚，完成后需要重启 Codex。

「恢复 Codex」会用上一次 `.bak` 备份恢复 `config.toml` 和 `auth.json`。恢复完成后需要重启 Codex。

## 使用参考图

在聊天里说「让我选一张参考图，保留构图，改成水彩画」，然后在弹出的窗口里选择一张 PNG 或 JPEG。也可以直接在消息里指定本机图片的完整路径。取消选图就会停止本次生成。

在 Windows 生图工作台，点击提示词下方的「选择参考图」。确认缩略图后，点击「使用参考图生成」。工作台会保留这张图，直到你更换、移除或关闭窗口。

参考图请求使用 `/images/edits`，只在移除参考图后才恢复使用 `/images/generations`。

## 自动切换渠道（1.5.0）

默认出图时，执行器首先使用当前渠道。遇到连接失败、限流、服务端故障、已知的参考图接口不兼容或无效图片响应时，依次尝试其他已保存的可用渠道。**备用渠道会收到相同的提示词、尺寸参数和参考图原文件**，各自使用自己的密钥和已选模型。每个渠道最多尝试一次，成功即停，不改默认设置。参考图请求跳过未启用参考图的渠道，绝不转成文生图。

- 在聊天里说「只用当前渠道」可禁用本次切换（`allow_fallback: false`）。明确指定 `channel` 或通过 `choose_model` 选模时默认不切换，可显式设置 `allow_fallback: true`。指定模型 ID 时只尝试保存了该模型的渠道。
- 工作台可取消勾选「故障时将提示词和参考图交给备用渠道」。命令行 `--generate -` 允许切换，传入具体渠道名则限定该渠道。
- 备用渠道默认按保存顺序排列。可选：在 `%LOCALAPPDATA%\ImageChannels\fallback-order.txt` 以 UTF-8 每行写一个渠道名，先写的优先，未列出的渠道排在后面。当前渠道始终优先。修改后下次生成生效。
- 本地输入错误、取消、普通参数错误、内容审核拒绝、已受理（HTTP 202）或受理情况不明的网络中断和超时会停止。若所有候选都失败，错误会按渠道汇总。上游是否对失败的请求计费取决于服务商。

一次 `generate_image` 即可完成整个过程。返回的 `attempts` 按顺序列出实际尝试的渠道，`channel` 和 `model` 是最终出图来源。`source_size` 为上游像素尺寸，`size` 为 PNG 最终尺寸。指定 `1024x1024` 等数值尺寸时，若上游返回尺寸不同，会在本机等比缩放并居中，长宽比不一致时补透明边。省略尺寸或使用 `auto` 保留原图尺寸。

## 从源码构建

仓库包含可运行的 Windows 插件。修改 `src/` 里的 C# 源码后，在仓库根目录执行下方命令，会重新生成 `plugins/image-channels/bin/ImageChannels.exe`。构建使用 Windows 自带的 .NET Framework C# 编译器。

```powershell
.\build.cmd
```

在 Windows 上使用 Python 3.9+ 运行 `python tests/fallback.py`。测试用临时渠道配置和本机 HTTP 服务加载构建出的执行器，覆盖文生图、参考图、多次失败、取消、限定渠道、无效输入和尺寸校验，无需真实渠道或 API Key。
