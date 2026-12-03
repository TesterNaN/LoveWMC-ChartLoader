#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""LoveWMC 自制谱导入器。

osu!mania .osu -> 游戏曲目文件夹，自动定位游戏目录。
依赖：Python 3 标准库 tkinter。
"""
import os
import re
import sys
import json
import glob
import shutil
import argparse
import subprocess
import tkinter as tk
from tkinter import filedialog, messagebox, ttk

try:
    import winreg
except ImportError:  # non-Windows, detection degrades gracefully
    winreg = None

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import osu2lwmc  # noqa: E402

CFG = os.path.join(HERE, "lwmc_importer.json")
BAD = '<>:"/\\|?*'
EXE = "LoveWMC.exe"
ASM = "GameAssembly.dll"


# ---------------- config ----------------
def load_cfg():
    try:
        with open(CFG, "r", encoding="utf-8") as f:
            return json.load(f)
    except Exception:
        return {}


def save_cfg(d):
    try:
        with open(CFG, "w", encoding="utf-8") as f:
            json.dump(d, f, ensure_ascii=False, indent=2)
    except Exception:
        pass


# ---------------- game detection ----------------
def fix_case(p):
    """Upper-case the drive letter so detected paths read normally."""
    if p and len(p) > 1 and p[1] == ":":
        return p[0].upper() + p[1:]
    return p


def dedupe(paths):
    seen, out = set(), []
    for p in paths:
        k = os.path.normcase(os.path.normpath(p))
        if k not in seen:
            seen.add(k)
            out.append(os.path.normpath(p))
    return out


def steam_roots():
    roots = []
    if winreg:
        for hive, key in ((winreg.HKEY_CURRENT_USER, r"Software\Valve\Steam"),
                          (winreg.HKEY_LOCAL_MACHINE, r"SOFTWARE\WOW6432Node\Valve\Steam"),
                          (winreg.HKEY_LOCAL_MACHINE, r"SOFTWARE\Valve\Steam")):
            try:
                with winreg.OpenKey(hive, key) as k:
                    for name in ("SteamPath", "InstallPath"):
                        try:
                            p = winreg.QueryValueEx(k, name)[0]
                            if p and os.path.isdir(p):
                                roots.append(os.path.normpath(p))
                        except OSError:
                            pass
            except OSError:
                pass
    for p in (r"C:\Program Files (x86)\Steam", r"C:\Program Files\Steam",
              r"D:\Steam", r"E:\Steam", r"D:\SteamLibrary", r"E:\SteamLibrary"):
        if os.path.isdir(p):
            roots.append(os.path.normpath(p))
    return [fix_case(x) for x in dedupe(roots)]


def steam_libraries(root):
    libs = [root]
    vdf = os.path.join(root, "steamapps", "libraryfolders.vdf")
    try:
        with open(vdf, "r", encoding="utf-8", errors="replace") as f:
            text = f.read()
        for m in re.finditer(r'"path"\s+"([^"]+)"', text):
            p = m.group(1).replace("\\\\", "\\")
            if os.path.isdir(p):
                libs.append(os.path.normpath(p))
    except OSError:
        pass
    return [fix_case(x) for x in dedupe(libs)]


def game_dirs_from_process():
    """Paths of a running LoveWMC.exe, empty when not running."""
    out = []
    try:
        ps = subprocess.run(
            ["powershell", "-NoProfile", "-Command",
             "(Get-Process LoveWMC -ErrorAction SilentlyContinue | Select-Object -First 1).Path"],
            capture_output=True, text=True, timeout=8)
        p = (ps.stdout or "").strip()
        if p and os.path.isfile(p):
            out.append(os.path.dirname(p))
    except Exception:
        pass
    return out


def normalize_game_dir(path):
    """Accept the game folder, its parent, or the Steam library entry."""
    if not path:
        return None
    path = os.path.normpath(str(path).strip().strip('"'))
    for c in (path,
              os.path.join(path, "game"),
              os.path.join(path, "..", "game"),
              os.path.join(path, "..")):
        c = os.path.normpath(c)
        if os.path.isfile(os.path.join(c, EXE)) and os.path.isfile(os.path.join(c, ASM)):
            return c
    return None


def detect_game_dir():
    """Return (game_dir, source) for the first usable LoveWMC install."""
    for d in game_dirs_from_process():
        hit = normalize_game_dir(d)
        if hit:
            return hit, "运行中的游戏进程"

    for root in steam_roots():
        for lib in steam_libraries(root):
            common = os.path.join(lib, "steamapps", "common")
            for d in sorted(glob.glob(os.path.join(common, "LoveWMC*"))):
                hit = normalize_game_dir(d)
                if hit:
                    return fix_case(hit), "Steam 库 %s" % fix_case(lib)
    return None, ""


# ---------------- osu parsing ----------------
def sanitize(name):
    out = "".join("_" if c in BAD else c for c in name).strip(" .")
    return out or "song"


def read_header(path):
    info = {}
    try:
        with open(path, "r", encoding="utf-8", errors="replace") as f:
            for line in f:
                if line.startswith("&"):
                    k, _, v = line[1:].partition(":")
                    info[k.strip()] = v.strip()
                else:
                    break
    except Exception:
        pass
    return info


def osu_meta(path):
    info = osu2lwmc.parse_osu(path)
    md = info["Metadata"]
    gen = info["General"]
    dif = info["Difficulty"]
    bg = ""
    try:
        with open(path, "r", encoding="utf-8-sig", errors="replace") as f:
            for line in f:
                s = line.strip()
                if s.startswith('0,0,"'):
                    bg = s[5:].strip('"')
                    break
    except Exception:
        pass
    return {
        "title": md.get("TitleUnicode") or md.get("Title") or "Unknown",
        "artist": md.get("ArtistUnicode") or md.get("Artist") or "Unknown",
        "creator": md.get("Creator") or "Unknown",
        "version": md.get("Version") or "",
        "mode": gen.get("Mode", "0"),
        "cs": dif.get("CircleSize", "4"),
        "audio": gen.get("AudioFilename", ""),
        "bg": bg,
        "notes": len(info["HitObjects"]),
    }


class App:
    def __init__(self, root):
        self.root = root
        root.title("LoveWMC 自制谱导入器")
        root.geometry("900x670")
        cfg = load_cfg()
        self.game_var = tk.StringVar(value=cfg.get("game", ""))
        self.lv_var = tk.StringVar(value=cfg.get("lv", "15"))
        self.folder_var = tk.StringVar()
        self.status_var = tk.StringVar(value="正在检测游戏目录…")
        self.auto_var = tk.BooleanVar(value=False)
        self.three_var = tk.BooleanVar(value=False)
        self.files = []

        top = ttk.Frame(root, padding=(8, 8, 8, 2))
        top.pack(fill="x")
        ttk.Label(top, text="游戏目录").pack(side="left")
        ttk.Entry(top, textvariable=self.game_var, width=62).pack(side="left", padx=6)
        ttk.Button(top, text="自动检测", command=self.detect).pack(side="left")
        ttk.Button(top, text="浏览…", command=self.pick_game).pack(side="left", padx=4)
        ttk.Button(top, text="刷新", command=self.refresh).pack(side="left")

        self.status = ttk.Label(root, textvariable=self.status_var, padding=(10, 0, 8, 6))
        self.status.pack(fill="x")

        body = ttk.PanedWindow(root, orient="horizontal")
        body.pack(fill="both", expand=True, padx=8)

        left = ttk.Frame(body)
        body.add(left, weight=3)
        ttk.Label(left, text="已安装的自制曲").pack(anchor="w")
        cols = ("folder", "title", "diffs", "auto")
        self.tree = ttk.Treeview(left, columns=cols, show="headings", height=14)
        for c, w, t in (("folder", 110, "文件夹"), ("title", 250, "曲名"), ("diffs", 60, "难度"), ("auto", 70, "自动演奏")):
            self.tree.heading(c, text=t)
            self.tree.column(c, width=w, anchor="w")
        self.tree.pack(fill="both", expand=True, pady=4)
        self.tree.bind("<<TreeviewSelect>>", lambda e: self.on_select())
        self.tree.bind("<Double-1>", lambda e: self.toggle_auto())

        lb = ttk.Frame(left)
        lb.pack(fill="x")
        ttk.Button(lb, text="切换自动演奏", command=self.toggle_auto).pack(side="left")
        ttk.Button(lb, text="打开文件夹", command=self.open_folder).pack(side="left", padx=6)
        ttk.Button(lb, text="删除曲目", command=self.delete_song).pack(side="left")

        right = ttk.Frame(body)
        body.add(right, weight=2)
        ttk.Label(right, text="导入 osu!mania 谱面").pack(anchor="w")
        fr = ttk.Frame(right)
        fr.pack(fill="x", pady=4)
        ttk.Button(fr, text="选择 .osu 文件…", command=self.pick_osu).pack(side="left")
        ttk.Button(fr, text="清空", command=self.clear_files).pack(side="left", padx=6)
        self.file_list = tk.Listbox(right, height=9)
        self.file_list.pack(fill="both", expand=True, pady=4)

        opts = ttk.LabelFrame(right, text="选项", padding=8)
        opts.pack(fill="x", pady=6)
        ttk.Label(opts, text="文件夹名").grid(row=0, column=0, sticky="w")
        ttk.Entry(opts, textvariable=self.folder_var).grid(row=0, column=1, sticky="ew", padx=4)
        ttk.Label(opts, text="等级 lv").grid(row=1, column=0, sticky="w")
        ttk.Entry(opts, textvariable=self.lv_var, width=8).grid(row=1, column=1, sticky="w", padx=4)
        ttk.Checkbutton(opts, text="单谱时也生成三个难度槽", variable=self.three_var).grid(
            row=2, column=0, columnspan=2, sticky="w")
        ttk.Checkbutton(opts, text="导入后开启自动演奏", variable=self.auto_var).grid(
            row=3, column=0, columnspan=2, sticky="w")
        opts.columnconfigure(1, weight=1)
        ttk.Button(right, text="导入到游戏", command=self.do_import).pack(fill="x", pady=4)

        self.log = tk.Text(root, height=7)
        self.log.pack(fill="x", padx=8, pady=(0, 8))

        if not normalize_game_dir(self.game_var.get()):
            self.detect()
        else:
            self.set_status(self.game_var.get(), "上次使用的目录")
        self.refresh()

    # ---------- status ----------
    def set_status(self, path, source):
        if path:
            self.status_var.set("已就绪：%s（%s）" % (path, source))
            self.status.configure(foreground="#1a7f37")
        else:
            self.status_var.set("没找到游戏目录：点「自动检测」，或手动选择 LoveWMC.exe 所在文件夹")
            self.status.configure(foreground="#c0392b")

    def detect(self):
        path, source = detect_game_dir()
        if path:
            self.game_var.set(path)
            self.set_status(path, source)
            self.logline("自动检测到游戏目录：" + path)
            self.refresh()
        else:
            self.set_status(None, "")
            self.logline("自动检测失败：Steam 库里没有 LoveWMC 安装")

    def pick_game(self):
        p = filedialog.askdirectory(title="选择游戏根目录（含 LoveWMC.exe，或它的上级）")
        if not p:
            return
        hit = normalize_game_dir(p)
        if hit:
            self.game_var.set(hit)
            self.set_status(hit, "手动选择")
            self.refresh()
        else:
            self.set_status(None, "")
            messagebox.showerror("路径不对", "这个目录里找不到 %s 和 %s。\n请选择 LoveWMC.exe 所在的文件夹。" % (EXE, ASM))

    # ---------- helpers ----------
    def game_dir(self):
        hit = normalize_game_dir(self.game_var.get())
        if hit and hit != self.game_var.get().strip():
            self.game_var.set(hit)
            self.set_status(hit, "已自动修正路径")
        return hit

    def songs_dir(self):
        g = self.game_dir()
        return os.path.join(g, "Mods", "LoveWMC", "songs") if g else ""

    def logline(self, s):
        self.log.insert("end", s + "\n")
        self.log.see("end")

    def refresh(self):
        keep = self.selected()
        for i in self.tree.get_children():
            self.tree.delete(i)
        d = self.songs_dir()
        if not d:
            return
        save_cfg({"game": self.game_var.get().strip(), "lv": self.lv_var.get()})
        if not os.path.isdir(d):
            return
        for name in sorted(os.listdir(d)):
            p = os.path.join(d, name)
            if not os.path.isdir(p):
                continue
            datas = sorted(f for f in os.listdir(p) if f.lower().startswith("data_") and f.lower().endswith(".txt"))
            hdr = read_header(os.path.join(p, datas[0])) if datas else {}
            auto = "开" if os.path.exists(os.path.join(p, "autoplay.txt")) else ""
            iid = self.tree.insert("", "end", values=(name, hdr.get("name", ""), len(datas), auto))
            if keep and name == keep:
                self.tree.selection_set(iid)
                self.tree.focus(iid)

    def selected(self):
        sel = self.tree.selection()
        if not sel:
            return None
        return self.tree.item(sel[0], "values")[0]

    def on_select(self):
        f = self.selected()
        if f:
            self.folder_var.set(f)

    def toggle_auto(self):
        f = self.selected()
        d = self.songs_dir()
        if not f or not d:
            messagebox.showinfo("提示", "先选一首曲子")
            return
        p = os.path.join(d, f, "autoplay.txt")
        if os.path.exists(p):
            os.remove(p)
            self.logline("自动演奏：关闭 " + f)
        else:
            open(p, "w").close()
            self.logline("自动演奏：开启 " + f)
        self.refresh()

    def open_folder(self):
        f = self.selected()
        d = self.songs_dir()
        if f and d:
            os.startfile(os.path.join(d, f))

    def delete_song(self):
        f = self.selected()
        d = self.songs_dir()
        if not f or not d:
            return
        if messagebox.askyesno("删除", "确定删除 %s ？" % f):
            shutil.rmtree(os.path.join(d, f), ignore_errors=True)
            self.logline("已删除 " + f)
            self.refresh()

    # ---------- import ----------
    def pick_osu(self):
        files = filedialog.askopenfilenames(title="选择 .osu（同一套的不同难度可一起选）",
                                            filetypes=[("osu 谱面", "*.osu")])
        for p in files:
            if p not in self.files:
                self.files.append(p)
        self.render_files()

    def clear_files(self):
        self.files = []
        self.render_files()

    def render_files(self):
        self.file_list.delete(0, "end")
        for p in self.files:
            try:
                m = osu_meta(p)
                tag = ""
                if m["mode"] != "3":
                    tag = "  [不是 mania]"
                elif m["cs"] not in ("4", "4.0"):
                    tag = "  [%s 键]" % m["cs"]
                self.file_list.insert("end", "%s [%s] %d 音符%s" % (m["title"], m["creator"], m["notes"], tag))
            except Exception as e:
                self.file_list.insert("end", "%s (解析失败: %s)" % (os.path.basename(p), e))
        if self.files and not self.folder_var.get().strip():
            try:
                self.folder_var.set(sanitize(osu_meta(self.files[0])["title"]))
            except Exception:
                pass

    def do_import(self):
        if not self.files:
            messagebox.showinfo("提示", "先选 .osu 文件")
            return
        songs = self.songs_dir()
        if not songs:
            self.detect()
            songs = self.songs_dir()
        if not songs:
            messagebox.showerror("错误", "找不到游戏目录，先点「自动检测」")
            return
        os.makedirs(songs, exist_ok=True)

        # group by set: same title+artist becomes one folder, one slot per difficulty
        groups = {}
        for p in self.files:
            m = osu_meta(p)
            key = (m["title"].strip().lower(), m["artist"].strip().lower())
            groups.setdefault(key, []).append((m, p))

        base = sanitize(self.folder_var.get().strip() or "song")
        lv = self.lv_var.get().strip() or "15"
        made = 0
        for gi, (key, items) in enumerate(groups.items()):
            items.sort(key=lambda x: x[0]["notes"])
            folder = base if gi == 0 else "%s_%d" % (base, gi + 1)
            if len(groups) == 1 and len(items) > 1 and not self.folder_var.get().strip():
                folder = sanitize(items[0][0]["title"])
            dest = os.path.join(songs, folder)
            os.makedirs(dest, exist_ok=True)

            slots = list(range(1, min(len(items), 3) + 1))
            if self.three_var.get() and len(slots) == 1:
                slots = [1, 2, 3]
            first = items[0]
            n = 0
            for idx, slot in enumerate(slots):
                m, p = items[idx % len(items)]
                a = argparse.Namespace(name=m["title"], composer=m["artist"], chart=m["creator"],
                                       lv=lv, difficulty=str(slot), music="test", plot=None)
                text, n = osu2lwmc.convert(osu2lwmc.parse_osu(p), a)
                with open(os.path.join(dest, "data_0%d.txt" % slot), "w", encoding="utf-8", newline="\r\n") as f:
                    f.write(text)

            src_dir = os.path.dirname(first[1])
            if first[0]["audio"]:
                src = os.path.join(src_dir, first[0]["audio"])
                if os.path.isfile(src):
                    shutil.copyfile(src, os.path.join(dest, "audio" + os.path.splitext(src)[1].lower()))
            if first[0]["bg"]:
                src = os.path.join(src_dir, first[0]["bg"])
                if os.path.isfile(src) and os.path.splitext(src)[1].lower() in (".png", ".jpg", ".jpeg"):
                    ext = ".png" if src.lower().endswith(".png") else ".jpg"
                    shutil.copyfile(src, os.path.join(dest, "bg" + ext))
            ap = os.path.join(dest, "autoplay.txt")
            if self.auto_var.get():
                open(ap, "w").close()
            elif os.path.exists(ap):
                os.remove(ap)

            made += 1
            self.logline("OK %s：%s / %s，%d 个难度，%d 音符" % (
                folder, first[0]["title"], first[0]["artist"], len(slots), n))

        if made:
            save_cfg({"game": self.game_var.get().strip(), "lv": lv})
            self.refresh()
            self.logline("完成，共 %d 首。重启游戏后出现在选曲列表。" % made)
            messagebox.showinfo("完成", "导入 %d 首，重启游戏后生效。" % made)


def main():
    root = tk.Tk()
    try:
        root.call("tk", "scaling", 1.25)
    except Exception:
        pass
    App(root)
    root.mainloop()


if __name__ == "__main__":
    main()
