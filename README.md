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
| 自动演奏 | 游戏 设置 →「音游设置」底部的「自动演奏」开关，与 `Mods/LoveWMC/autoplay_all.txt` 文件联动 |
| 音频音量/预览淡入 | 自制谱音乐遵循主音量 × 音游音乐音量设置；选曲预览按游戏原逻辑从 30s（曲长>35s）或 0s 起播并 0.8s 淡入，曲终自动重播；游玩音乐不淡入 |
| 更新检测 | 启动时计算 `GameAssembly.dll` / `global-metadata.dat` 的 SHA-256，与测试过的版本不一致时在 `mod.log` 和 BepInEx 日志写 `UPDATE DETECTED` 警告；若同时有钩子挂不上/类名方法名对不上，弹窗提示“模组加载失败，可能是因为游戏版本更新，请前往仓库下载最新版” |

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

Malody V 的 `.mc` 谱面（支持正/负/零流速、BPM 变化与长按）：

```bash
python tools/mc2lwmc.py "Symphony Op.1 -CHAOS-\1623402464.mc" -o "game/Mods/LoveWMC/songs/symphony/data_01.txt" \
    --name "Symphony Op.1 -CHAOS-" --composer "Laur" --chart "CCgame" --lv 24 --difficulty 3 --music test
```

- Malody `scroll` 是倍率（可为负或 0），按 `scroll × BPM / 起始 BPM` 换算成 LoveWMC 的 `SPEED` 倍率（`--no-bpm-scale` 可关闭 BPM 归一化）；BPM 变化点也会生成对应的 `SPEED` 事件
- 自动读取 BGM note 的 `offset`（毫秒）；Malody 中正值表示音频延后播放，LoveWMC 音频从 0 起播，因此所有音符/流速时间减去 offset（`--no-offset` 关闭，`--offset N` 覆盖）
- 音频与封面需要自行放到同一曲目文件夹（`audio.ogg/mp3`、`bg.jpg/png`）；封面用 `meta.background` 指向的文件（如 `Symphony Op.1 -CHAOS-.jpg`），Malody 目录里的 `cover.jpg` 往往只是默认占位图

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

模组是 BepInEx 6 (IL2CPP) 插件，源码在 `plugin/`。

需要 .NET SDK 6+，并准备一份 BepInEx 6 bleeding edge（Unity.IL2CPP, win-x64）解压目录：

```bat
cd plugin
set BEPINEX_CORE=C:\path\to\BepInEx\core
build.bat
```

产物是 `plugin\bin\Release\net6.0\LoveWMC.ChartLoader.dll`。也可以直接复制仓库里的
`bin\LoveWMC.ChartLoader.dll` 到 `BepInEx\plugins\`。

导入器 exe 需要 Python 3.12 + PyInstaller：

```bat
cd tools
build_exe.bat
```

CI 在 `.github/workflows/build.yml`：push 时编译插件 + 导入器 exe 并打包
`LoveWMC-ChartLoader.zip` 作为 artifact；推 tag 时自动把 zip 挂到对应 Release。

## 实现要点

- **BepInEx 加载**：`winhttp.dll` doorstop 启动 .NET 6 运行时加载插件，不修改游戏原始文件。
- **运行期解析**：所有钩子和字段偏移都通过 `GameAssembly.dll` 导出的 il2cpp API 按类名/方法名解析，游戏更新换了地址不需要改 RVA。
- **5 字节 relay 钩子**：`E9 <rel32>` 跳到近地址 relay，保存易失寄存器后进 C# dispatcher；放行时临时还原原函数头 5 字节再调用。
- **初始化时机**：插件加载阶段完成类解析、曲目扫描、曲目表合并、钩子安装；同时后台线程等 FMOD 就绪后预取曲目音频，避免首次加载卡顿。
- **伪造 TextAsset**：借一个内置谱面的 native 指针 + 托管字符串，返回给游戏一个“看起来正常”的 TextAsset。
- **曲目表按内容识别**：`get_text` 返回的表头是 `Id\tLock\tmusic...` 时替换成合并后的表，不依赖对象地址。
- **音频**：托管 `AudioClip` 相关 API 在该版本被裁剪，改为直接调用 `fmodstudio.dll` 的 FMOD Core 接口，排程在游戏同一个 DSP 时钟上。
- **封面**：运行时建 `Texture2D` + `Sprite` 返回给 `Resources.Load`，切场景后失效会重建。
- **设置页开关**：克隆原 `SkipToggle` / `SkipText` 到音游设置面板，禁用克隆体上的 `LocalizedText` 后写入「自动演奏」，通过 `Toggle.Set` 钩子同步 `autoplay_all.txt`。

## 已知限制

- 谱面只有 4 轨；难度槽固定三个按钮。
- 分发的 BepInEx 固定为 be.793（IL2CPP win-x64）；插件使用 5 字节函数头跳转，依赖被钩函数开头 5 字节可覆盖。
- 游戏更新检测只比较文件哈希并写警告，不会自动阻止加载；函数/字段解析失败时看 `Mods\LoveWMC\mod.log`。
- 必须从 Steam 启动（游戏需要 Steam 初始化），或保留 `steam_appid.txt`。
- 新增曲目后需要**重启游戏**才会出现在列表里；音频/封面/自动演奏开关的改动在同一进程内即时生效。

## 源码

- `plugin/Plugin.cs` —— 插件本体（钩子、谱面/音频/封面、设置页开关）
- `plugin/LoveWMC.ChartLoader.csproj`、`plugin/build.bat` —— 构建脚本
- `legacy/native/` —— 旧的 `version.dll` 代理方案源码与二进制，仅作参考
- `tools/` —— 谱面转换（osu / MalodyV）、校验、导入器 GUI、exe 构建脚本

技术细节见 [docs/TECHNICAL.md](docs/TECHNICAL.md)，安全说明见 [docs/SECURITY.md](docs/SECURITY.md)。

## 目录结构

```
bin/        预编译插件 LoveWMC.ChartLoader.dll
plugin/     BepInEx 插件源码与构建脚本
legacy/     旧版 version.dll 方案（仅存档）
docs/       技术细节、安全说明
tools/      谱面转换、校验、导入器 GUI
samples/    示例曲目
shots/      封面图
```

## License

MIT，见 [LICENSE](LICENSE)。游戏本体与素材版权归 DIFFUSE MEMORY / LoveStoryProject 所有，本仓库只包含自制代码。
