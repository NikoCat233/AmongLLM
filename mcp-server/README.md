# AmongLLM MCP Server

The server supports MCP over stdio and Streamable HTTP. Both transports use the same local service and WebSocket bridge for Among Us mod instances.

## Configure a client

### stdio

The published executable requires the .NET 10 ASP.NET Core Runtime. In clients that accept a command and arguments, use the absolute path to `mcp-server.exe` and pass `--stdio`. For Codex or the ChatGPT desktop app, the shared `~/.codex/config.toml` entry looks like this:

```toml
[mcp_servers.amongllm]
command = 'D:\path\to\AmongLLM\artifacts\mcp-server\mcp-server.exe'
args = ["--stdio"]
startup_timeout_sec = 20
tool_timeout_sec = 190
```

The server can also be launched as `dotnet <absolute path to mcp-server.dll> --stdio` from a regular build. Each stdio process gets its own MCP session. It checks `/healthz` on both supported ports and starts a single background HTTP process on demand. The game's WebSocket connects to that process. Closing stdin cancels pending calls for that stdio session.

Some clients, including Codex on Windows, clean up the entire stdio process tree when a session closes. To keep game connections available across sessions in those clients, run `./scripts/Start-McpServer.ps1` from a separate terminal. The same stdio configuration then reuses the HTTP service.

### Streamable HTTP

To run the HTTP server in the foreground during development, use the .NET 10 SDK:

```powershell
dotnet restore
dotnet run --no-launch-profile
```

The server binds only to loopback. It tries `127.0.0.1:26767` first and falls back to `127.0.0.1:26768` when that address is occupied. If both ports are unavailable, startup fails. MCP is available at `/mcp`; game plugins connect to `/game/ws`. `/healthz` reports the selected port, protocol version, and process `serverId`, which is also included in the plugin registration acknowledgement. The server accepts requests with loopback hosts and rejects browser origins hosted outside loopback.

Register an HTTP MCP server at either `http://127.0.0.1:26767/mcp` or `http://127.0.0.1:26768/mcp`, depending on the startup message.

The initialization response advertises tools and resources. The server currently exposes game operations through tools and has no MCP resources or resource templates: `resources/list` returns `{"resources":[]}` and `resources/templates/list` returns `{"resourceTemplates":[]}`, with no pagination cursor. The SDK handles these discovery requests normally when Codex adds or refreshes the connection; resource subscriptions and list-change notifications are not advertised. See the [Codex MCP documentation](https://developers.openai.com/codex/mcp/) and [OpenAI MCP server guide](https://developers.openai.com/plugins/build/mcp-server).

## Game bridge protocol v1

The first WebSocket frame must be a JSON registration:

```json
{"type":"register","protocolVersion":1,"instanceId":"00000000-0000-0000-0000-000000000001","processId":1234,"workingDirectory":"D:\\Game\\20260929","gameVersion":"2026.9.29","modVersion":"1.0.0","platformType":"Itch","capabilities":["capture_screenshot","click_sequence"]}
```

The server responds with `registered`, its `serverId`, and the instance ID. A rejected registration receives `{ "type":"error", "error":{"code":"...","message":"..."} }` before the server closes the socket. Plugins send `heartbeat` frames with a monotonically increasing `seq` and a structured `state`. The server expires instances after 15 seconds without a heartbeat and sends a `ping` every five seconds. A plugin may answer with `pong`.

Registration requires a positive `processId` and a fully qualified `workingDirectory`. Both are retained in `list_instances` / `get_game_status` so agents can manage the correct process and checkout; the connection log includes them as structured fields.

Commands have a unique `id`, `operation`, `payload`, and UTC `deadlineUtc`. Plugins answer with a matching `response` frame whose `error` is `{ "code":"...", "message":"..." }` on failure. Long operations may send matching `progress` frames with `progress`, optional `total`, and `message`. Commands are serialized per game instance, including across reconnects, and the deadline includes time spent waiting for that slot. A timeout or client cancellation sends `{ "type":"cancel", "id":"...", "reason":"timeout|client" }` when the socket allows it. The plugin should stop queued or active work with that ID. Cancellation is best effort after an operation has started, and the server never replays an action.

Incoming WebSocket text messages are limited to 32 MiB so screenshot PNG responses larger than 1 MiB can pass. The server does not log command payloads or response bodies.

`click_sequence` uses ordered steps:

```json
[
  {"kind":"click","selector":{"name":"ContinueButton"},"timeoutMs":5000},
  {"kind":"wait","milliseconds":500},
  {"kind":"waitForButton","selector":{"label":"Online"},"timeoutMs":10000},
  {"kind":"click","selector":{"label":"Online"},"timeoutMs":5000}
]
```

`get_screen` accepts an optional case-insensitive substring `filter` on object names, paths, labels, input types, and visible text. Filtered responses retain screen metadata and action IDs. `set_text` uses the `screenId` and Unity control instance ID from that response and revalidates both before changing the text.

Agents should specify `timeoutMs` on each `click` and `waitForButton` step to state the maximum wait for a missing button. Omitted values default to **5000 ms**; explicit values may be 1–60000 ms. A `click` step waits for its button before clicking, and an unavailable button stops the sequence when its step limit or the overall deadline expires.

`read_game_logs` returns Unity and BepInEx log entries with sequence numbers. Pass `nextSequence` back as `afterSequence` for incremental reads. The optional `sources`, `levels`, and case-insensitive substring `filter` apply before `limit`. Each response also includes ring-buffer cursor details and the path or error for the local JSONL mirror.

`send_rpc` accepts `targetNetId`, `callId`, `sendOption`, optional `targetClientId`, and an ordered `fields` array. `send_hazel_message` accepts a complete structured Hazel envelope as its `message` argument. RPC mode contains `targetNetId` and `callId`:

```json
{"mode":"rpc","targetNetId":123,"callId":5,"sendOption":"Reliable","targetClientId":-1,"fields":[{"type":"packedInt32","value":-2},{"type":"string","value":"hello"}]}
```

Raw mode contains the ordered writer instructions, including every `start`/`end` tag and any protocol-specific fields such as a room game ID:

```json
{"mode":"raw","sendOption":"Reliable","fields":[{"type":"start","tag":5},{"type":"int32","value":123},{"type":"start","tag":6},{"type":"packedUInt32","value":12},{"type":"bytes","value":"AAEC"},{"type":"end"},{"type":"end"}]}
```

Typed fields support `bool`, `byte`, `sbyte`, `int16`, `uint16`, `int32`, `uint32`, `packedInt32`, `packedUInt32`, `float`, `string`, `vector2`, and base64 `bytes`. Raw `start` and `end` tags must be balanced and may nest up to 16 levels. The game plugin builds the writer on its Unity main thread.

## Tools

The [Mcp](Mcp) directory groups tool implementations by feature, matching the [GamePlugin source layout](../game-plugin/README.md#tool-source-layout). [GameTools.cs](Mcp/GameTools.cs) contains shared dispatch code. Hosting and the game WebSocket protocol live in [Hosting](Hosting) and [Transport](Transport).

- Instance and state: `list_instances`, `get_game_status`, `get_room_status`
- Servers and rooms: `list_game_servers`, `set_game_server`, `host_online_game`, `join_online_game`, `host_local_game`, `join_local_game`
- Display and UI: `capture_game_screenshot`, `set_window_state`, `close_game`, `get_screen`, `set_text`, `click_button`, `click_sequence`
- Account: `get_account_info`, `set_login_type`, `set_itch_token`, `set_epic_token`, `login_with_itch_token`, `login_with_epic_token`, `run_login_flow`, `force_logout`, `check_itch_ownership`
- Game actions: `send_chat_message`, `send_rpc`, `send_hazel_message`, `snap_to`
- Object and code inspection: `list_net_objects`, `read_net_object_properties`, `write_net_object_property`, `execute_csharp`
- Diagnostics: `list_loaded_mods`, `read_game_logs`

Both `host_online_game` and `join_online_game` accept either a `serverIndex` from `list_game_servers` or a trusted matchmaking `serverUrl`. With no target, hosting uses the selected region and joining searches by room code. An unknown join index also uses the game's room search. Hosting supports `Normal` (default) and `HideNSeek`. Wait a few seconds after hosting before joining by the four- or six-letter room code. A timed-out call has an unknown outcome. Check `get_room_status` or `get_game_status` before retrying.

Use `host_local_game` and `join_local_game` for direct LocalGame tests. Both accept a UDP `port` (default 22023). Joining also takes the host IPv4 address as `ip`. The host call reports a port conflict to MCP.

Keep the game window in the foreground by default. Call `set_window_state` only when the user requests a change. Pass `width` and `height` together to change resolution, or pass `fpsLimit` to cap FPS and disable VSync. Pass `title` to add text after the AmongLLM title prefix, or an empty string to clear it. The MCP registration suffix remains visible while connected. Omit `state` to keep the current window state. Use `close_game` to request a normal exit, including while login is pending.

`get_room_status` reads the current `GameData` roster live. Its `players` array is sorted by `clientId`; each entry includes `isHost`, PUID, friend code, `playerId`, level, all available outfits, position when a PlayerControl exists, `roleType`, `isDead`, and a `playerInfo` summary. `playerInfoReady` is false while game data has not been created.

## Server logs

The server writes readable console logs as `[HH:mm:ss] [Level] message`, using local time and omitting category names, event IDs, and duplicate scopes. Levels and command outcomes use ANSI colors on an interactive console. Colors are disabled when standard output is redirected, `NO_COLOR` is set, or `TERM=dumb`; set `Logging:Console:FormatterOptions:ColorBehavior` to `Enabled` to force color for redirected output, or `Disabled` to turn it off. On Windows, redirected ANSI output also requires `DOTNET_SYSTEM_CONSOLE_ALLOW_ANSI_COLOR_REDIRECTION=1`. `NO_COLOR` and `TERM=dumb` still disable ANSI output. Control characters in log text are escaped. Each line of a multiline message or exception has the same prefix. .NET framework and MCP library logs default to Warning and above, hiding routine hosting and request messages while retaining diagnostics. These levels can be adjusted in `appsettings.json` beside the server assembly; configuration is loaded from that directory regardless of the working directory used to launch the server.

Application logs cover startup, port fallback, WebSocket acceptance, registration/reconnection/disconnection, and command completion/error/timeout/transport failures. Routine queued, sent, and cancellation events are Debug-level; successful completions are Information-level, while actionable failures remain visible as warnings or errors. Command events include the instance, process, command ID, operation, elapsed time, outcome, and bounded payload/result summaries. RPC and Hazel summaries show target IDs, send options, typed scalar/vector fields, and bounded string values; SnapTo summaries show the network object ID and coordinates. Byte payload contents, credentials, code, chat/text contents, screenshot data, game log entries, and arbitrary inspection results remain omitted or redacted. Plugin error messages are sanitized and included to make failures actionable.

`set_login_type` sets an itch client's default login type to `offline`, `itch` (initial default), or `epic`. `run_login_flow` uses that default unless the call specifies a type. Use `set_itch_token` with an itch key or `set_epic_token` with an Epic Games Account `access_token`, `id_token`, or `refresh_token`. The refresh-token flow signs in through EOS Auth before EOS Connect. Online login waits up to 15 seconds and handles supported first-sign-in and friend-code prompts. Check `loginReady` and `loginOverlayOpen` before entering a room. Restart a client before using it online after `set_login_type(force:true)` or `force_logout` interrupts an unfinished login.

`check_itch_ownership` reads the default first page of itch.io's owned keys through the system proxy and returns whether it contains Among Us (game ID 257677). It also returns false if the lookup fails or the credential lacks permission.

`execute_csharp` executes code inside the game process and can read credentials, hang, or crash that process. Use it only with trusted snippets. MCP receives the complete exception text, including inner exceptions and stack traces.

## Tests

```powershell
dotnet test .\tests\tests.csproj
```

Tests use fake WebSocket game clients; they do not launch Among Us.
