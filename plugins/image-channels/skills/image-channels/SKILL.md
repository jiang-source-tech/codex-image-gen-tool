---
name: image-channels
description: Use first for ordinary image generation requests with the user's saved Windows image channels, opening image channel settings, or listing and choosing an OpenAI Images compatible provider in Codex. Do not use the built-in imagegen tool for ordinary requests when this plugin is enabled.
---

Use the plugin's `image_channels` tools for the user's saved image channels.

- Routing rule: when the user says "生成图片", "生图", "画一张", or equivalent and does not explicitly request the built-in `imagegen` tool, use this plugin's `generate_image` tool. Do not call the built-in imagegen tool for that request.
- Keep this plugin's saved channel and model as the image generation configuration. Do not ask the user to configure `imagegen`; the built-in skill has no plugin-overridable provider setting.
- To configure API credentials, call `open_channel_settings`. The user enters credentials and adds models in the Windows channel manager. The workbench's channel and model dropdowns set the defaults for later calls. Never ask for a key in chat.
- To find saved channels, model IDs, and defaults, call `list_channels`.
- When the user asks to open a picker, change their default, or choose a model in the chat, call `choose_image_model`. It presents a native form and saves the confirmed selection. Only use the Windows workbench when the user requests it or no chat form is available.
- When asked to let the user pick the model for an image they already requested, call `generate_image` with `choose_model: true`. A cancellation means stop without generating.
- When asked to generate an image, call `generate_image`. Pass `channel` or `model` when requested, or omit them to use the selected channel and its last selected model. Pass `size` when the user requests a size the channel supports. Use the requested absolute PNG path, or a new filename in the chat's normal output directory. Create the directory first if needed.
- For reference-based generation, pass the absolute Windows path of one user-designated PNG or JPEG as `reference_path`. If the user wants to pick a file or the attachment has no accessible local path, use `choose_reference: true` instead. Never drop the reference to retry as text-only.
- Call `generate_image` once. The executor handles fallback internally: by default the active channel is tried first and eligible saved backups can receive the same prompt and reference. Do not pass `channel` just to name the default. An explicitly requested channel or `choose_model: true` pins the selection unless the user requests fallback (`allow_fallback: true`). Pass `allow_fallback: false` for single-provider requests. Stop on cancellation or error; do not start another round of attempts.
- Report the actual `channel` and, when switched, the `attempts` order. If `size` differs from `source_size`, the executor fitted the image locally.
- After a successful call, show the returned local PNG inline and link to the file. If no channels are configured, open the settings panel and tell the user what to enter.
