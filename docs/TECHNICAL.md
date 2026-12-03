# 技术细节

这份文档说明 DLL 到底做了什么、碰了哪里、为什么可以放心。所有源码都在 `src/`：
`mod.cpp`（加载器本体）、`proxy.cpp`（导出转发）、两个 `.def`、`build.bat`。

## 1. 为什么是 version.dll

Unity 的 il2cpp 游戏启动时，系统会从游戏目录和 System32 里加载 `version.dll`（版本信息 API）。
在游戏目录放一个同名 DLL，Windows 会优先加载它，于是我们的代码在游戏进程里跑起来。

问题是这样会顶掉系统库：游戏（以及 Unity 自己）调用 `GetFileVersionInfoW` 之类的函数会失败。
所以本模组是一个**代理 DLL**：

- `src/version_exports.def` 导出 17 个和系统 `version.dll` 同名的函数
- 每个函数都转发给同目录的 `version_orig.dll`（安装时从 `%SystemRoot%\System32\version.dll` 复制过来）
- 游戏调用这些函数时行为与原版完全一致

`version_orig.dll` 是微软的系统文件，所以仓库不打包它，`install.bat` 在安装时复制。

## 2. 怎么拿到 il2cpp 函数的地址

游戏是 Unity 2021.3.8f1 + il2cpp（metadata v29），代码被 AOT 编译进 `GameAssembly.dll`，
函数按 RVA 固定。模组里所有 RVA 都写成常量，例如：

| 用途 | RVA |
|---|---|
| `UnityEngine.Resources.Load(string, Type)` | `0x17c6b50` |
| `UnityEngine.TextAsset.get_text()` | `0x17caf90` |
| `AudioManager.PlayMusicBGMScheduled` | `0x2ca4f0` |
| `DynamicAudioVisualizer.Update` | `0x31c830` |

打补丁前先校验函数头几个字节，不匹配就放弃（说明游戏更新了），并在日志写
`prologue mismatch`，不会带着错位的偏移继续 patch 把游戏搞崩。

## 3. 钩子怎么装

每个钩子 5 个字节：`E9 <rel32>` 跳到模块启动时用 `VirtualAlloc` 分配的 relay。
relay 做三件事：

1. 保存会被破坏的易失寄存器
2. 把上下文交给 `DetourCommon(regs, id)`
3. 恢复寄存器，跳回原函数 + 5 继续执行

“放行”时的做法是：临时把原函数头 5 字节还原 → 调原函数 → 再打回去，全程在同一个
临界区（`g_cs`）里，避免多线程下别的线程跳进半销毁的 relay。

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

## 6. 封面

游戏用 `Resources.Load<Sprite>("MusicGame/<文件夹>/bg")` 取封面。
模组读 `bg.png` / `bg.jpg`，`ImageConversion.LoadImage` 解成 `Texture2D`，
再用 `Sprite.Create` 包一层返回；同样用 gchandle 钉住防止被回收。
切场景后 Sprite 可能失效，所以在每次谱面加载时把缓存全部作废，下次重新生成。

## 7. 这个 DLL 不做什么

- 不联网：没有任何 socket / http 调用，没有 `WinINet`、`urlmon` 引用
- 不读游戏以外的文件：只读 `Mods\LoveWMC\` 下的曲目、写 `Mods\LoveWMC\mod.log`
- 不改游戏文件：`GameAssembly.dll`、`resources.assets` 都不动
- 不注入别的进程：只在自己被加载的进程里干活
- 卸载：删掉 `version.dll` 和 `version_orig.dll` 即恢复原状

想验证的话：`dumpbin /imports version.dll` 看导入表，或者直接读 `src/mod.cpp`。
