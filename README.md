# LoveWMC ChartLoader

为《恋爱音游痴 / LOVE WMC》加一个**外部自制谱加载器**：不用改游戏文件、不用重打包 `resources.assets`，谱面、音频、封面全部从 `Mods/LoveWMC/songs/` 实时读取。

An external custom-chart loader for **LOVE WMC** (Unity 2021.3.8f1 + il2cpp).
Charts, audio and cover art are read at runtime from `Mods/LoveWMC/songs/`.

![cover](shots/cover-16x9.jpg)

## 功能

| 功能 | 说明 |
|---|---|
| 自制谱面 | 任意 4 键谱面，`data_01..data_10` 对应难度槽 |
| 自制音频 | `audio.wav / mp3 / ogg / flac`，走游戏自己的 FMOD 与 DSP 时钟，判定不漂 |
| 自制封面 | `bg.png / jpg`，选曲列表缩略图和左侧大图都生效 |
| 曲目表合并 | 自制曲自动追加到游戏曲库，不用改 `RhyhmMusic` |
| 导入器 GUI | `tools/lwmc_importer.py`，把 osu!mania 谱面一键转成游戏曲目 |
| 选曲试听 | 自制曲在选曲界面有预览音频，切歌自动停 |
| 自动演奏 | 游戏设置 →「音游设置」里的「自动演奏」开关，与 `Mods/LoveWMC/autoplay_all.txt` 文件联动；导入器顶部也可切换 |

## 安装

1. 到 [Releases](../../releases) 下载 `LoveWMC-ChartLoader-vX.Y.Z.zip` 并解压。
2. 关掉游戏，双击 `install.bat`（默认装到 Steam 的 LoveWMC Demo 目录；也可拖一个自定义路径给它）。
   安装器会把 BepInEx 6（IL2CPP bleeding edge）和插件 `LoveWMC.ChartLoader.dll` 一起装好。
3. 从 Steam 启动游戏。

手动安装：把包里的 `BepInEx/`、`dotnet/`、`winhttp.dll`、`doorstop_config.ini` 复制到游戏根目录
（和 `LoveWMC.exe` 同级），插件在 `BepInEx/plugins/LoveWMC.ChartLoader.dll`。
如果以前装过旧的 `version.dll` 版本，先删掉游戏目录里的 `version.dll` 和 `version_orig.dll`。

安装后游戏目录里会多出：

```
game\
    winhttp.dll          <- BepInEx doorstop 加载器
    doorstop_config.ini
    dotnet\              <- BepInEx 自带的 .NET 6 运行时
    BepInEx\
        core\            <- BepInEx 6 (IL2CPP)
        plugins\LoveWMC.ChartLoader.dll
        interop\         <- 首次启动自动生成的 il2cpp 代理程序集
    Mods\LoveWMC\
        mod.log          <- 模组运行日志，出问题先看这里
        songs\
            <曲目文件夹>\
                data_01.txt
                audio.mp3
                bg.jpg
```

卸载：删掉 `BepInEx`、`dotnet`、`winhttp.dll`、`doorstop_config.ini` 和 `Mods` 文件夹即可，游戏本体没有任何改动。
旧的 `version.dll` 原生代理源码保留在 `legacy/native/`，不再随 release 分发。

## 快速开始：从 osu!mania 导入

导入器支持直接选 `.osz` 谱面包（自动解压出谱面、音频、封面），也支持单张 `.osu`。

```bash
# 单张谱面
python tools/osu2lwmc.py "Some Song [4K].osu" -o "game/Mods/LoveWMC/songs/mysong/data_01.txt" \
    --name "Some Song" --composer "Artist" --chart "Mapper" --lv 12 --difficulty 3 --music test
```

或者用图形界面：

```
LoveWMC-Importer.exe       <- release 包自带，无需装 Python
run_importer.bat           <- 有 exe 就用 exe，没有就用 tools/lwmc_importer.py
```

导入器可以：

- **自动检测游戏目录**：读 Steam 注册表 + `libraryfolders.vdf` 找到所有 Steam 库，扫 `steamapps/common/LoveWMC*`；游戏正在运行时会直接取进程路径；手填路径时父目录/`game` 子目录都能自动纠正
- 选 `.osu` 文件后会弹出一个**导入窗**：
  - 每个音频文件一个选项卡，一本选项卡 = 一个游戏曲目文件夹
  - 每页顶部只有 **歌曲名**（原样显示，可改）；曲目文件夹名固定用递增数字（1、2、3…，自动跳过已存在的目录）
  - 中间是解析到的难度列表，下方三个槽对应 CASUAL / HARD / MEGA
- 每个槽是「`[lv] 难度名`」，lv 可以手填，并且**必须从左到右严格递增**（如 10 < 12 < 14），不满足时确定按钮不可用
- 勾选顺序决定槽位，取消某个难度会清空它占据的槽，其余槽不动，至少选一个才能点确定
- 同一个曲目只放一份音频：如果所选难度用了不同音频（变速谱），会自动拆成多首，各带自己的音频
- 不是 mania 或不是 4 键的谱面会在列表里标出来
- 每个曲目 = 1 个音频 + 最多 3 个难度槽，超出部分由难度选择窗决定怎么拆
- 左侧列表可以打开文件夹、删除曲目

## 谱面格式

```
&name:曲名
&composer:作曲
&chart:谱师
&lv:12
&difficulty:3          # 1=CASUAL 2=HARD 3=MEGA
&music:test            # 有 audio.* 时只是占位符
&plot:                 # 可选，剧情文件
SPEED,3.243,1.0000     # SPEED,时间(秒),倍率[,保持到秒]
1.500,1                # 点按：时间,轨道(1-4)
2.000,3.500,2          # 长条：开始,结束,轨道
```

- 时间单位是秒，保留 3 位小数
- 轨道 1–4 对应 D / F / J / K
- `//` 开头的行是注释

## 从源码构建

需要 Visual Studio 2022（或更新的 MSVC 工具链，x64）。

```bat
cd src
build.bat
```

产出 `src\version.dll`，复制到游戏目录即可。构建流程：

1. `lib` 从 `version_orig.def` 生成导入库 `version_orig.lib`
2. `cl` 编译 `mod.cpp` + `proxy.cpp`（`/MT` 静态运行库）
3. `link` 用 `version_exports.def` 导出 17 个 `version.dll` 同名接口，全部转发到 `version_orig.dll`

CI 在 `.github/workflows/build.yml`，每次 push 会编译并上传 `version.dll` 构建产物。

## 实现要点

- **代理 DLL**：游戏加载 `version.dll` 时我们先接管，17 个导出全部转发给 `version_orig.dll`，行为与原版一致。
- **固定偏移打补丁**：给 `UnityEngine.Resources.Load(string, Type)` 和 `UnityEngine.TextAsset.get_text()` 打 5 字节 `jmp`，跳到模块自己分配的 relay；打补丁前校验函数头字节，不匹配就停用对应功能而不是崩游戏。
- **惰性初始化**：第一次被拦截的调用才解析 il2cpp 类、扫描曲目、合并曲目表，避开启动期竞态。
- **伪造 TextAsset**：借一个内置谱面的 native 指针 + 托管字符串，返回给游戏一个“看起来正常”的 TextAsset。
- **曲目表按内容识别**：`get_text` 返回的表头是 `Id\tLock\tmusic...` 时替换成合并后的表，不依赖对象地址。
- **音频**：托管 `AudioClip` 相关 API 在该版本被裁剪，改为直接调用 `fmodstudio.dll` 的 FMOD Core 接口，排程在游戏同一个 DSP 时钟上。
- **封面**：运行时建 `Texture2D` + `Sprite` 返回给 `Resources.Load`，切场景后失效会重建。

## 已知限制

- 谱面只有 4 轨；难度槽固定三个按钮。
- 偏移按 2026-12-13 更新后的 Demo（Steam build 27314921）固定，游戏再更新后若函数头变化，日志会写 `prologue mismatch` 并自动停用对应功能；其余钩子按 il2cpp 方法名运行时解析。
- 必须从 Steam 启动（游戏需要 Steam 初始化），或保留 `steam_appid.txt`。
- 新增曲目后需要**重启游戏**才会出现在列表里；音频/封面/开关的改动在同一进程内即时生效。

## 源码

`src/` 里就是完整源码，没有二进制黑盒：

- `src/mod.cpp`   —— 加载器本体（代理、钩子、谱面/音频/封面）
- `src/proxy.cpp` —— 17 个导出转发
- `src/*.def`     —— 导出表
- `src/build.bat` —— 一条命令编出 `version.dll`

技术细节见 [docs/TECHNICAL.md](docs/TECHNICAL.md)，安全说明（这个 DLL 不联网、不碰游戏文件）
见 [docs/SECURITY.md](docs/SECURITY.md)。

## 目录结构

```
bin/       发布用的 DLL
docs/      技术细节、安全说明
src/       模组源码与构建脚本
tools/     谱面转换、校验、导入器 GUI
samples/   示例曲目
shots/     封面图
```

## License

MIT，见 [LICENSE](LICENSE)。游戏本体与素材版权归 DIFFUSE MEMORY / LoveStoryProject 所有，本仓库只包含自制代码。
