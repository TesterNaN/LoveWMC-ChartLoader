# 技术细节

这份文档说明模组做了什么、碰了哪里、为什么可以放心。当前版本是 BepInEx 6 (IL2CPP) 插件，
源码在 `plugin/`（`Plugin.cs` + `.csproj`）。旧的 `version.dll` 原生代理保留在 `legacy/native/` 供参考。

## 1. 为什么用 BepInEx

BepInEx 6 bleeding edge 的 IL2CPP 分支自带 doorstop（`winhttp.dll` 代理）和 Il2CppInterop，
游戏启动时把 .NET 运行时和插件加载进游戏进程。用户只需要装 BepInEx，再把
`bin/LoveWMC.ChartLoader.dll` 放进 `BepInEx/plugins/`，和给别的 Unity 游戏装模组一样。
插件不修改游戏目录里的任何原生文件。

## 2. 怎么拿到 il2cpp 函数地址

游戏是 Unity 2021.3.8f1 + il2cpp（metadata v29），代码被 AOT 编译进 `GameAssembly.dll`。
插件不硬编码任何 RVA：启动时用 `GameAssembly.dll` 导出的 il2cpp API
（`il2cpp_domain_assembly_open`、`il2cpp_class_from_name`、`il2cpp_class_get_method_from_name`）
按类名/方法名解析函数指针，字段偏移用 `il2cpp_class_get_field_from_name` +
`il2cpp_field_get_offset` 读取。游戏更新换了函数地址也能继续工作；只有类名/方法名
被改名或被裁剪时才需要改代码。

## 3. 钩子怎么装

每个钩子 5 个字节：`E9 <rel32>` 跳到模块用 `VirtualAlloc` 在附近分配的 relay。
relay 做三件事：

1. 保存会被破坏的易失寄存器（及标志位）
2. 把上下文交给 C# 的 `DetourCommon(regs, id)`
3. 恢复寄存器后直接返回调用方（返回原函数的值）

“放行”时的做法是：临时把原函数头 5 字节还原 → 直接调原函数 → 再打回 5 字节跳转，
全程在同一个临界区（`g_cs`）里。

`DetourDouble` / `DetourFloat` 用来处理 xmm0 返回值的函数（比如 `GetMusicBGMLength`）。

## 4. 谱面加载的原理

游戏从 `Resources.Load("musicgame/<文件夹>/data_01")` 读谱面，返回一个 `TextAsset`，
再调 `TextAsset.get_text` 拿字符串。

模组在 `Resources.Load` 返回前把结果换掉：

1. 看到 key 以 `musicgame/` 开头，记下当前曲目文件夹
2. 如果这个文件夹在 `Mods/LoveWMC/songs/` 下存在同名目录，就读 `data_0N.txt`
3. 用 `il2cpp_object_new(TextAsset)` 伪造一个对象，把字符串塞进去
   （借一个内置 TextAsset 的 native 指针，字符串用 `il2cpp_string_new` 现造，
   再用 `il2cpp_gchandle_new` 把它钉住，防止 GC 回收）

曲目表同理：`RhyhmMusic` 这个 TextAsset 的内容是 `Id Lock music ...` 的 TSV，
模组把自制曲追加进去。因为 Unity 每次读取都会返回新的 TextAsset 包装对象，
对象地址不可靠，所以判断依据是**内容**：只要 `get_text` 的结果以 `Id\tLock` 开头，
就替换成合并后的表。

## 5. 音频

这个版本的托管音频 API（`AudioClip.Create` / `PlayScheduled` / `AudioSettings.dspTime`）被裁剪了，
调用会返回 null。所以模组直接调用游戏自带的 `LoveWMC_Data/Plugins/x86_64/fmodstudio.dll`：

```
FMOD5_System_CreateSound     读 wav/mp3/ogg/flac
FMOD5_System_PlaySound       播放
FMOD5_Channel_SetDelay       排程
FMOD5_ChannelGroup_GetDSPClock  拿游戏同一个 DSP 时钟
FMOD5_Channel_SetPosition    选曲试听定位
FMOD_Studio_EventInstance_Stop  停掉游戏原本的 BGM
```

判定线用的是 DSP 时钟，所以自制音频和谱面不会漂。

### 音量与预览淡入

自制音频走 FMOD Core 的 `Channel`，不经过 Studio 的 VCA / EventInstance，所以游戏自身的音量设置和预览淡入默认影响不到它。插件按游戏代码补齐：

- **音量设置**：运行时按字段名取 `AudioManager.vcaMaster`、`AudioManager.vcaMusicBGM`，用 `FMOD_Studio_VCA_GetVolume` 读出主音量与音游音乐音量，设为 `Channel_SetVolume` 的目标值（两者乘积）。`RhythmGameManager.Update` 每帧重读一次，游玩中拖动音量滑块即时生效。
- **预览界面淡入**（只作用于选曲预览，游玩音乐无淡入）：
  - 游戏 `MusicDataManager.PlaySelectedMusicPreview()` 调 `AudioManager.PlayMusicDataBGM()`，随后 `StartPreviewFromConfiguredTime()` 启动 `SetPlaybackTo30Seconds` 协程：等 `IsMusicBGMPlaying()` 为真；读 `GetMusicBGMLength()`；长度 >35s 时从 30s 开始，否则从 0 开始；`SetMusicBGMVolume(0)` → `SeekMusicBGM(offset*1000)` → 每帧 `fadeElapsed += Time.deltaTime`、`SetMusicBGMVolume(clamp01(fadeElapsed/0.8))`；0.8s 后恢复 `SetMusicBGMVolume(1)`。
  - 插件为 `AudioManager.SetMusicBGMVolume(float)` 装了带 xmm1 捕获的 5 字节 relay 钩子，记录游戏传入的淡入系数并乘到自制 Channel 的音量上；`SeekMusicBGM(int ms)` 对自制频道执行 `FMOD5_Channel_SetPosition` 并修正起始 DSP 时间；`IsMusicBGMPlaying()` 查询 `FMOD5_Channel_IsPlaying`，曲终返回 false，游戏的 `UpdatePreviewLoop` 会按原逻辑重新调用 `PlaySelectedMusicPreview` 实现循环。
  - `PlayMusicBGM` 与 `PlayMusicDataBGM` 使用各自的钩子 id / PatchSite，互不串线。

游玩音乐由 `PlayMusicDataBGMScheduled` 在 DSP 时钟排程，保持原游戏行为不做淡入。

## 6. 封面

游戏用 `Resources.Load<Sprite>("MusicGame/<文件夹>/bg")` 取封面。
模组读 `bg.png` / `bg.jpg`，`ImageConversion.LoadImage` 解成 `Texture2D`，
再用 `Sprite.Create` 包一层返回；同样用 gchandle 钉住防止被回收。
切场景后 Sprite 可能失效，所以在每次谱面加载时把缓存全部作废，下次重新生成。

## 7. 插件不做什么

- 不联网：没有任何 socket / http 调用，没有 `WinINet`、`urlmon` 引用
- 不读游戏以外的文件：只读写 `Mods\LoveWMC\` 下的曲目、日志和自动演奏标记
- 不改游戏文件：`GameAssembly.dll`、`resources.assets` 都不动，钩子只在内存中
- 不注入别的进程：只被 BepInEx 加载进游戏进程
- 卸载：删掉 `BepInEx`、`dotnet`、`winhttp.dll`、`doorstop_config.ini` 和 `Mods\LoveWMC` 即恢复原状

想验证的话：`dumpbin /imports BepInEx\plugins\LoveWMC.ChartLoader.dll` 看导入表
（只有 `KERNEL32.dll` 和 .NET 运行时符号），或者直接读 `plugin/Plugin.cs`。

## 8. 游戏更新检测

插件启动时计算以下两个文件的 SHA-256 并写进 `mod.log`：

| 文件 | 测试版本（Steam build 27314921，2026-12-13） |
|---|---|
| `GameAssembly.dll` | `0d739a57e30452e7fc12c8475475e41093e6b72db2121d806efddeaf5801c959`（37,594,624 字节） |
| `global-metadata.dat` | `3380471d167d5c0beac00eb5d138c2fda9415c78619716052eb65ed73447780c`（8,987,664 字节） |

任一哈希变化时在 `mod.log` 写 `game: UPDATE DETECTED`，同时通过 BepInEx 写 `LogWarning`。
检测只做提示，不阻止加载：大部分钩子和字段都是运行时按名字解析的，通常更新后仍可工作；
如果功能异常，按 `mod.log` 里缺失的类名/方法名/字段名改 `plugin/Plugin.cs` 即可。

### 加载失败自检

启动时会把以下失败逐条记到 `mod.log` 的 `failure:` 行：

- 必需的类/方法/字段解析失败（`TextAsset`、`Resources.Load`、`get_text`、`AudioManager` 方法、`RhythmGameManager.Update`、`DynamicAudioVisualizer.GetSpectrumData`、`SettingManager` 方法、`Toggle.Set`、`RPG` 字段等）
- 5 字节钩子目标代码指针为空、函数头前 5 字节不是可覆盖的序言（以 `E9`/`EB`/`E8`/`C3`/`CC`/`00` 开头会拒绝安装并记录）、relay 分配失败、`InitializeMod` 失败

**同时满足**「检测到游戏更新（哈希不一致）」和「失败列表非空」时，插件会在后台线程调用
`MessageBoxW` 弹出一次提示：

```
LoveWMC 模组加载失败，可能是因为游戏版本更新，请前往仓库下载最新版：
https://github.com/TesterNaN/LoveWMC-ChartLoader/releases

失败项：
- ...
详情见 Mods\LoveWMC\mod.log
```

游戏没有更新（哈希一致）或所有依赖都解析成功时不会弹窗，只写日志。

失败按影响分两级：

- **局部失败**（某条音频方法、某个字段、设置页钩子等）：只不装那一项钩子，对应功能退回游戏原版行为，其余功能照常
- **核心初始化失败**（`InitializeMod` 返回 false）：`Resources.Load` / `TextAsset.get_text` 的钩子会立刻还原并清空目标指针，之后不再重试初始化，游戏按完全未装模组的状态运行；只会弹一次更新/失败提示
