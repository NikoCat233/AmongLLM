# AmongLLM

Among Us 游戏控制桥，支持 MCP stdio 和 Streamable HTTP。多个 MCP 会话可以共用一个服务进程。BepInEx IL2CPP 插件通过 WebSocket 注册各个游戏实例、上报状态、执行命令并自动重连。

## 构建和运行

需要 .NET 10 SDK；完整测试还需要本机安装 .NET 6 运行时。游戏插件目标为安装内的 .NET 6 / BepInEx IL2CPP，并使用实际游戏生成的 interop DLL。

发布的 MCP 服务为框架依赖的单文件程序，运行时需要安装 .NET 10 ASP.NET Core Runtime。服务配置文件保留在程序旁边。

```powershell
./scripts/Build.ps1 -GamePath D:\Game\20260929
```

`artifacts/AmongLLM-game-plugin.zip` 是安装包：将其中的 `BepInEx` 文件夹合并到游戏目录。插件固定发布为依赖宿主 .NET 6 的单个 `AmongLLM.GamePlugin.dll`，Roslyn 编译器依赖内嵌，无需复制其他依赖 DLL 或运行时。也可以直接将 `artifacts/game-plugin/BepInEx/plugins/AmongLLM/AmongLLM.GamePlugin.dll` 放入 `BepInEx/plugins/`。安装后的插件在游戏启动时自动接入服务。

从旧版多 DLL 包升级时，先备份并移除旧 `BepInEx/plugins/AmongLLM/` 目录，再安装单 DLL，避免旧版 Roslyn 或 `System.*` DLL 残留。脚本编译器固定为与游戏内 .NET 6 框架程序集兼容的 Roslyn 4.3.1，无需修改游戏的 `dotnet/` 目录。仅发布插件的命令见 [插件说明](game-plugin/README.md)。

## MCP 客户端配置

**stdio（自动启动）**。将 `command` 设为发布版 `mcp-server.exe` 的绝对路径，参数填 `--stdio`。在本仓库根目录运行以下命令，可为 ChatGPT 桌面端和 Codex 注册同一份本机配置。

```powershell
codex mcp add amongllm -- (Resolve-Path ./artifacts/mcp-server/mcp-server.exe).Path --stdio
```

也可以在 ChatGPT 桌面端的设置中搜索 **MCP 服务器**，添加 STDIO 服务器，填入可执行文件的绝对路径和 `--stdio`。在输入框输入 `/mcp` 可以查看连接状态。Windows 上的 Codex 会随会话清理子进程；需要跨会话保持游戏连接时，先独立启动 HTTP 服务，stdio 会话会自动复用。全局 TOML 示例和后台启动命令见 [服务端配置](mcp-server/README.md#stdio)。配置依据见 [ChatGPT MCP 文档](https://learn.chatgpt.com/docs/extend/mcp?surface=cli#connect-codex-to-an-mcp-server)。

**Streamable HTTP（手动启动）**。默认地址为 `http://127.0.0.1:26767/mcp`，端口被占用时使用 `26768`。如要切到 HTTP，启动服务后在另一个终端用实际地址重新注册全局配置。

```powershell
./scripts/Start-McpServer.ps1
# 在另一个终端运行
$endpoint = ./scripts/Select-McpEndpoint.ps1
codex mcp add amongllm --url $endpoint
```

其他 MCP 客户端可直接使用脚本输出的 URL。若旧检出目录里还有项目级 `[mcp_servers.amongllm]`，切换前请移除该条目，避免 Codex 把两种传输的字段合并。前台服务会记录实际监听地址、游戏实例连接和命令结果，日志格式见 [服务端日志](mcp-server/README.md#logging)。

## 能力

| 类别 | 工具 |
| --- | --- |
| 多实例与状态 | `list_instances`、`get_game_status` |
| 服务器与房间 | `list_game_servers`、`set_game_server`、`host_online_game`、`join_online_game`、`host_local_game`、`join_local_game`、`get_room_status` |
| 游戏画面与窗口 | `capture_game_screenshot`、`set_window_state`、`close_game` |
| 结构化 UI | `get_screen`、`set_text`、`click_button`、`click_sequence` |
| 账号 | `get_account_info`、`set_itch_token`、`login_with_itch_token`、`force_logout` |
| 游戏消息 | `send_chat_message`、`send_rpc`、`send_hazel_message` |
| 位置与网络对象 | `snap_to`、`list_net_objects`、`read_net_object_properties`、`write_net_object_property` |
| 诊断与扩展 | `execute_csharp`、`list_loaded_mods`、`read_game_logs` |

所有游戏命令指定 `instanceId`。点击序列支持依次点击、固定等待和等待按钮出现；单个游戏实例中的命令按顺序执行。断线、取消和超时会停止尚未执行的步骤，已完成的操作不会自动重放。

`host_online_game` 和 `join_online_game` 均可指定 `serverIndex`（来自 `list_game_servers`）或 `serverUrl`（匹配服务的 HTTP(S) 基础地址），两者任选其一。省略目标时，建房使用当前选区，加房由游戏搜索房间。建房默认 Normal，可选 HideNSeek。加房接收 4 或 6 位房间代码，建房后等几秒再加入。

LocalGame 可直接用 `host_local_game(port?)` 建房，再用 `join_local_game(ip, port?)` 加入。端口默认 22023，`ip` 使用 IPv4 地址。同一电脑上的第二个客户端可用 `127.0.0.1` 加入。`get_room_status` 实时列出按 client ID 排序的玩家，包含 PUID、好友代码、玩家 ID、外观、等级、位置、角色类型、死亡与房主状态。

每个 `click` / `waitForButton` 步骤应由 agent 明确给出 `timeoutMs`，省略时默认 5000 毫秒；按钮在上限内未出现就停止序列。注册、实例列表与状态中包含客户端的 `processId` 和 `workingDirectory`，便于定位进程和目录。

房主可以读写房间内所有已注册网络对象，并对其他玩家 SnapTo。普通客户端可以读取对象，写入和 RPC 限于自己拥有的对象。属性修改返回本地读回结果；要同步给其他玩家，需要调用游戏对应的 RPC 或序列化路径。

Itch 客户端可先调用 `set_itch_token` 传入 API key，再调用 `login_with_itch_token`。只在游戏进程中保存 key，隔离 AppData 时也可使用。登录最多等待 15 秒，可用同一 token 续接当前登录。命令通过游戏原有流程处理首次 Sign In、成功确认和好友代码注册。等待期间可读取日志和定位实例。仅做 LocalGame 测试时可用 `force_logout` 结束未完成的登录，之后要重启客户端才能重新上线。进入房间前可通过 `get_game_status` 确认 `loginReady` 为 true、`loginOverlayOpen` 为 false。

`send_rpc` 直接使用 `StartRpcImmediately` / `FinishRpcImmediately`。`send_hazel_message` 接受完整的类型化 writer 指令，包含原始 Hazel 标签嵌套。C# 片段在游戏进程内运行；正常异步续体回到 Unity 主线程，超时不能安全中断同步死循环。

`get_screen` 的可选 `filter` 按不区分大小写的子串筛选对象，并保留屏幕元数据与操作 ID。`read_game_logs` 的 `filter` 在 `limit` 前筛选日志，后续可将 `nextSequence` 传给 `afterSequence` 增量读取。完整实时流从插件初始化开始镜像到 `%LOCALAPPDATA%/AmongLLM/logs/<instanceId>.jsonl`。返回值也包含启动日志路径和内存或磁盘丢失计数。

两端协议和参数示例见 [服务端说明](mcp-server/README.md)，游戏 API、安装依赖和行为限制见 [插件说明](game-plugin/README.md)。

## 验证范围

`Build.ps1` 运行服务端、插件传输测试及独立 .NET 6 脚本执行测试，再发布两端及 mod ZIP。测试覆盖真实 HTTP MCP 初始化/工具发现、两端 WebSocket 协议、多实例、端口回退、断线与取消、日志游标/镜像、主线程续体和嵌套属性写回。

插件已使用 `D:\Game\20260929` 的实际 interop 构建。自动化测试不启动游戏；截图、账号切换、房主操作及 Hazel 远端接收仍需要游戏内验收，构建与托管协议测试不构成这部分运行证据。

单 DLL 另经真实 Among Us 2026.9.29 / .NET 6.0.7 进程实测：通过 HTTP MCP 执行 C# 表达式、Unity API、`Plugin` 全局变量、LINQ、异步主线程续体及 Roslyn 语法 API 均成功；四个 Roslyn 程序集从内存加载，插件目录无需附带依赖 DLL。
