# Changelog

## v0.1.2 - 2026-12-03

### 导入器
- 去掉按曲目的自动演奏开关，只保留全局开关（`Mods/LoveWMC/autoplay_all.txt`）
- 按「曲名 + 作曲 + 音频文件」分组：同一套谱里换过音频的版本（变速谱）自动拆成独立曲目
- 每个曲目最多 3 个难度槽，超出的自动拆成 `<曲名>_2`、`_3` …
- 单张谱可勾选铺满三个难度槽
- 提供 PyInstaller 打包脚本，release 内含 `LoveWMC-Importer.exe`，不需要装 Python


## v0.1.1 - 2026-12-03

### 导入器
- 自动检测游戏目录：Steam 注册表 + `libraryfolders.vdf` 遍历所有库，扫描 `steamapps/common/LoveWMC*`
- 游戏运行时优先用进程路径；手填路径支持父目录、`game` 子目录自动纠正
- 顶部状态栏显示检测结果，未找到时红色提示
- 一次选多张同套谱面时合并到一个文件夹，按音符数排成多个难度槽
- 非 mania / 非 4 键谱面在待导入列表里标出
- 导入时自动创建 `Mods/LoveWMC/songs`


## v0.1.0 - 2026-12-03

首个公开版本。

### 谱面
- 从 `Mods/LoveWMC/songs/<曲目>/data_XX.txt` 加载自制谱面，支持 4 轨、长条、`SPEED` 变速
- 自制曲自动合并进游戏曲库（`RhyhmMusic`），无需改游戏资源
- 难度槽 1/2/3 对应 CASUAL / HARD / MEGA

### 音频
- 支持 `audio.wav / mp3 / ogg / flac`，由 FMOD 解码
- 直接调用 `fmodstudio.dll` 的 Core 接口播放，并与游戏判定共用 DSP 时钟
- 选曲界面试听，切歌自动停；音频在后台线程预开流并缓存
- 拦截 `PlayMusicBGMScheduled` 等接口，替换为自制音频

### 封面
- `bg.png / jpg` 作为曲目封面，列表缩略图与详情大图都生效
- 运行时生成 `Texture2D + Sprite`，场景切换后自动重建

### 导入器
- `tools/lwmc_importer.py`：osu!mania `.osu` → 游戏曲目，自动转换谱面、拷贝音频与封面
- 图形界面管理曲目：一键开关自动演奏、打开文件夹、删除曲目

### 自动演奏
- 按曲目开关：`songs/<曲目>/autoplay.txt`
- 全局开关：`Mods/LoveWMC/autoplay_all.txt`（导入器顶部勾选）
- 开歌时读取，不需要重启游戏

### 工具
- `tools/osu2lwmc.py`：命令行转换器
- `tools/lwmc_check.py`：谱面格式校验
