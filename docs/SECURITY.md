# 安全说明

这个仓库里的 `version.dll` 会注入到 LoveWMC 的游戏进程里，所以有必要说清楚它做什么、
不做什么，以及怎么自己验证。

## 它做什么

1. 作为代理 DLL 顶替系统 `version.dll`，17 个导出全部转发给 `version_orig.dll`
2. 用固定偏移 + 函数头校验的方式，给 4 个 il2cpp 函数装跳转钩子：
   `Resources.Load`、`TextAsset.get_text`、音乐播放相关、以及可视化器的 `IsMusicBGMPlaying`
3. 从 `Mods\LoveWMC\songs\` 读自制谱面 / 音频 / 封面，返回给游戏
4. 写一份日志 `Mods\LoveWMC\mod.log`

## 它不做什么

| 常见误解 | 实际 |
|---|---|
| 偷偷联网回传数据 | 没有任何网络 API，代码里没有 socket / HTTP / WinINet |
| 上传你的账号或存档 | 只读写 `Mods\LoveWMC\` 目录 |
| 改游戏文件 | `GameAssembly.dll` / `resources.assets` 一个字节都不改 |
| 注入其他进程 | 只在自己被加载的进程里运行（游戏目录里的 DLL 只被游戏加载） |
| 常驻后台 | 没有服务、没有自启动、没有计划任务 |
| 强更 / 强制验证 | 不联网，没有任何验证 |

## 怎么验证

```bat
dumpbin /imports bin\version.dll
```

导入表里只会看到 `KERNEL32.dll`、`USER32.dll`（很少）以及从 `version_orig.dll` 导入的那 17 个函数。
没有任何网络相关 DLL。

源码在 `src/mod.cpp`（约 1400 行）和 `src/proxy.cpp`，改一行就要重新编译，行为和源码一致。

## 关于 `version_orig.dll`

它是**微软的系统文件**（`C:\Windows\System32\version.dll`），本仓库不打包、不再分发。
`install.bat` 在安装时从系统目录复制一份并改名，仅用于让代理 DLL 转发调用。

## 卸载

删掉游戏目录下的 `version.dll`、`version_orig.dll`，需要的话再删 `Mods` 文件夹，游戏完全恢复原样。
