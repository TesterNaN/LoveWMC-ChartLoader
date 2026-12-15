# 说明：这个模组做了什么

当前版本是 **BepInEx 6 (IL2CPP) 插件**，源码在 `plugin/Plugin.cs`，编译产物是
`bin/LoveWMC.ChartLoader.dll`。旧的 `version.dll` 代理方案已移到 `legacy/native/`，release 不再分发。

## 它做什么

1. 作为普通 BepInEx 插件被 BepInEx 加载进游戏进程（BepInEx 通过 `winhttp.dll` doorstop 启动）
2. 运行时通过 `GameAssembly.dll` 导出的 il2cpp API 按类名/方法名解析函数指针，用 5 字节跳转 + 近地址 relay 挂钩：
   - `UnityEngine.Resources.Load(string, Type)` / `TextAsset.get_text()`
   - `AudioManager` 的 BGM 播放/停止/暂停/跳转/时长接口
   - `RhythmGameManager.Update`（自动演奏开关）
   - `DynamicAudioVisualizer.GetSpectrumData`
   - `SettingManager.InitializeMusicGamePanel` / `ShowMusicGameSettings`
   - `UnityEngine.UI.Toggle.Set`（设置页「自动演奏」开关）
3. 从 `Mods\LoveWMC\songs\` 读取自制谱面 `data_XX.txt`、音频 `audio.*`、封面 `bg.*`
4. 通过游戏自带的 `fmodstudio.dll` 播放自制音频；用 Unity 自带 API 生成封面 Sprite
5. 写运行日志 `Mods\LoveWMC\mod.log`
6. 仅当你在游戏设置里切换「自动演奏」时，创建或删除 `Mods\LoveWMC\autoplay_all.txt`

## 它不做什么

| 常见误解 | 实际 |
|---|---|
| 联网回传数据 | 插件代码里没有任何网络 API、socket、HTTP 调用 |
| 上传账号或存档 | 只读写游戏目录下的 `Mods\LoveWMC\` |
| 改游戏文件 | `GameAssembly.dll`、`resources.assets` 等游戏文件不会被修改；所有钩子都在内存里 |
| 注入其他进程 | 只在被 BepInEx 加载的游戏进程内运行 |
| 常驻后台 | 没有服务、没有自启动、没有计划任务 |
| 强制更新 / 验证 | 不联网，没有任何验证逻辑 |

## 怎么验证

```bat
dumpbin /imports BepInEx\plugins\LoveWMC.ChartLoader.dll
```

导入表只会看到 `KERNEL32.dll`（`LoadLibraryA` / `GetProcAddress` / `VirtualProtect` /
`VirtualAlloc` / `FlushInstructionCache`）和 .NET 运行时相关符号，没有网络相关 DLL。

源码在 `plugin/Plugin.cs`，`dotnet build` 即可复现 `bin/LoveWMC.ChartLoader.dll`。

## 分发包里的第三方内容

- BepInEx 6 bleeding edge（Unity.IL2CPP，win-x64，`be.793`）：LGPL-2.1 开源许可
- BepInEx 自带的 .NET 6 运行时（`dotnet/`）
- `winhttp.dll`：BepInEx doorstop 加载器

插件本身只读写 `Mods\LoveWMC\`，不碰系统目录和游戏原始文件。

## 卸载

删掉游戏目录下的 `BepInEx`、`dotnet`、`winhttp.dll`、`doorstop_config.ini` 以及 `Mods\LoveWMC`
（如果装了旧版再删 `version.dll` / `version_orig.dll`），游戏完全恢复原样。
