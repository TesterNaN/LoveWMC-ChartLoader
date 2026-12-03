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
def next_numeric_folder(root, taken=None):
    """First free integer folder name in the songs directory."""
    taken = taken or set()
    i = 1
    while True:
        name = str(i)
        if name not in taken and not os.path.isdir(os.path.join(root, name)):
            return name
        i += 1


def unique_folder(root, name):
    candidate = name
    i = 2
    while os.path.isdir(os.path.join(root, candidate)):
        candidate = "%s_%d" % (name, i)
        i += 1
    return candidate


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



# ---------------- difficulty picker ----------------
BAD_CHARS = '<>:"/|?*'


def compress_folder_name(title):
    """Auto naming rule for the song folder: drop spaces, replace illegal
    characters, collapse repeats. The display name is never touched."""
    s = "".join("_" if c in BAD_CHARS else c for c in title)
    s = "".join(ch for ch in s if not ch.isspace())
    while "__" in s:
        s = s.replace("__", "_")
    s = s.strip(" ._")
    return s or "song"


class AudioTab:
    """One audio file = one game song folder = three difficulty slots."""

    SLOT_NAMES = ("CASUAL", "HARD", "MEGA")
    DEFAULT_LV = (10, 12, 14)

    def __init__(self, parent, items, default_name, default_folder):
        self.items = items
        self.slots = [None, None, None]
        self.frame = ttk.Frame(parent)
        self.name_var = tk.StringVar(value=default_name)
        self.folder_var = tk.StringVar(value=default_folder)

        head = ttk.Frame(self.frame)
        head.pack(fill="x", padx=8, pady=(8, 0))
        ttk.Label(head, text="歌曲名").pack(side="left")
        ttk.Entry(head, textvariable=self.name_var, width=38).pack(side="left", padx=(4, 14))
        ttk.Label(head, text="文件夹").pack(side="left")
        ttk.Entry(head, textvariable=self.folder_var, width=26).pack(side="left", padx=4)
        ttk.Button(head, text="用数字", command=self.use_number).pack(side="left")
        ttk.Button(head, text="用曲名", command=self.apply_rule).pack(side="left", padx=(4, 0))

        # --- checklist ---
        mid = ttk.Frame(self.frame)
        mid.pack(fill="both", expand=True, padx=8, pady=(6, 0))
        canvas = tk.Canvas(mid, bg="white", highlightthickness=1,
                           highlightbackground="#d0d0d6", bd=0)
        bar = ttk.Scrollbar(mid, orient="vertical", command=canvas.yview)
        canvas.configure(yscrollcommand=bar.set)
        canvas.pack(side="left", fill="both", expand=True)
        bar.pack(side="right", fill="y")
        inner = tk.Frame(canvas, bg="white")
        canvas.create_window((0, 0), window=inner, anchor="nw", tags="inner")
        inner.bind("<Configure>", lambda e: canvas.configure(scrollregion=canvas.bbox("all")))
        canvas.bind("<Configure>", lambda e: canvas.itemconfigure("inner", width=e.width))

        self.vars = []
        self.row_labels = []
        for i, (m, p) in enumerate(items):
            row = tk.Frame(inner, bg="white")
            row.pack(fill="x", padx=6, pady=1)
            slot_lbl = tk.Label(row, text=".", width=3, bg="white", fg="#c0c0c8",
                                font=("Microsoft YaHei", 10, "bold"))
            slot_lbl.pack(side="left")
            var = tk.BooleanVar(value=False)
            ttk.Checkbutton(row, variable=var, command=lambda i=i: self.toggle(i)).pack(side="left")
            tk.Label(row, text="%2d." % (i + 1), width=4, bg="white", fg="#999",
                     font=("Consolas", 9), anchor="w").pack(side="left")
            tk.Label(row, text=m.get("version") or "(无难度名)", bg="white", fg="#1a1a1a",
                     font=("Microsoft YaHei", 10), anchor="w", width=18).pack(side="left")
            tk.Label(row, text="%5d 音符" % m.get("notes", 0), bg="white", fg="#666",
                     font=("Microsoft YaHei", 9), anchor="e", width=10).pack(side="left")
            self.vars.append(var)
            self.row_labels.append(slot_lbl)

        # --- slots ---
        bottom = ttk.Frame(self.frame)
        bottom.pack(fill="x", padx=8, pady=(6, 2))
        self.cells = []
        self.lv_vars = []
        for i in range(3):
            box = tk.Frame(bottom, bg="white", highlightthickness=1, highlightbackground="#d0d0d6")
            box.grid(row=0, column=i, padx=(0, 6), sticky="w")
            tk.Label(box, text="槽 %d %s" % (i + 1, self.SLOT_NAMES[i]), bg="white", fg="#777",
                     font=("Microsoft YaHei", 9)).pack(anchor="w", padx=8, pady=(4, 0))
            row = tk.Frame(box, bg="white")
            row.pack(anchor="w", padx=8, pady=(2, 4))
            lv_var = tk.StringVar(value="")
            lv_entry = ttk.Entry(row, textvariable=lv_var, width=4, justify="center",
                                 font=("Consolas", 10))
            lv_entry.pack(side="left")
            lv_var.trace_add("write", lambda *a: self.validate())
            name = tk.Label(row, text="空", bg="white", fg="#b0b0b8",
                            font=("Microsoft YaHei", 10), wraplength=104, justify="left")
            name.pack(side="left", padx=(6, 0))
            self.cells.append({"frame": box, "lv": lv_entry, "name": name})
            self.lv_vars.append(lv_var)

        self.hint = tk.Label(self.frame, text="勾选难度，填难度值（从左到右严格递增）",
                             bg="#f3f3f5" if False else "#ffffff", fg="#777",
                             font=("Microsoft YaHei", 9), anchor="w")
        self.hint.pack(fill="x", padx=10)

    # ---- naming ----
    def apply_rule(self):
        self.folder_var.set(compress_folder_name(self.name_var.get()))

    def use_number(self):
        if getattr(self, "number_default", ""):
            self.folder_var.set(self.number_default)

    # ---- selection ----
    def toggle(self, idx):
        if self.vars[idx].get():
            if idx in self.slots:
                return
            if None in self.slots:
                slot = self.slots.index(None)
                self.slots[slot] = idx
                self.lv_vars[slot].set(str(self.next_lv(slot)))
            else:
                self.vars[idx].set(False)
                self.hint.configure(text="这个音频最多选三个难度，先取消一个", fg="#c0392b")
                self.refresh()
                return
        else:
            if idx in self.slots:
                slot = self.slots.index(idx)
                self.slots[slot] = None
                self.lv_vars[slot].set("")
        self.refresh()

    def next_lv(self, slot):
        prev = 0
        for i in range(slot):
            try:
                prev = max(prev, int(self.lv_vars[i].get()))
            except ValueError:
                pass
        return max(self.DEFAULT_LV[slot], prev + 1, 1)

    def refresh(self):
        for i, lab in enumerate(self.row_labels):
            if i in self.slots:
                lab.configure(text=str(self.slots.index(i) + 1), fg="#1a7f37")
            else:
                lab.configure(text=".", fg="#c0c0c8")
        for i, cell in enumerate(self.cells):
            idx = self.slots[i]
            if idx is None:
                cell["name"].configure(text="空", fg="#b0b0b8")
                cell["lv"].configure(state="disabled")
                cell["frame"].configure(highlightbackground="#d0d0d6")
            else:
                m = self.items[idx][0]
                cell["name"].configure(text=m.get("version") or "(无难度名)", fg="#1a1a1a")
                cell["lv"].configure(state="normal")
        self.validate()

    def values(self):
        out, prev = [], None
        for i in range(3):
            idx = self.slots[i]
            if idx is None:
                continue
            try:
                lv = int(self.lv_vars[i].get().strip())
            except ValueError:
                return None
            if lv <= 0 or (prev is not None and lv <= prev):
                return None
            prev = lv
            out.append((len(out) + 1, self.items[idx], lv))
        return out

    def validate(self):
        vals = self.values()
        picked = [i for i in self.slots if i is not None]
        ok = bool(picked) and vals is not None
        if not picked:
            self.hint.configure(text="勾选难度，填难度值（从左到右严格递增）", fg="#777")
        elif vals is None:
            self.hint.configure(text="难度值要填正整数，并且从左到右严格递增", fg="#c0392b")
        else:
            self.hint.configure(text="难度值：" + " < ".join(str(v[2]) for v in vals), fg="#1a7f37")
        for i, cell in enumerate(self.cells):
            if self.slots[i] is None:
                continue
            bad = vals is None
            cell["frame"].configure(highlightbackground=("#c0392b" if bad else "#d0d0d6"))
        return ok

    def result(self):
        vals = self.values()
        if not vals:
            return None
        name = self.name_var.get().strip()
        folder = self.folder_var.get().strip()
        if not name:
            name = self.items[0][0]["title"]
        if not folder:
            folder = compress_folder_name(name)
        return {"name": name, "folder": folder, "picks": vals}


class DifficultyPicker:
    """Square modal. One tab per audio file; each tab is one resulting song."""

    def __init__(self, parent, title, items, songs_dir=None):
        self.result_data = None
        self.tabs = []
        self.songs_dir = songs_dir
        self.window = tk.Toplevel(parent)
        self.window.title(title)
        self.window.transient(parent)
        self.window.resizable(False, False)
        self.window.protocol("WM_DELETE_WINDOW", self.on_cancel)
        self.window.configure(bg="#f3f3f5")

        # group by audio, keep first-appearance order
        order, buckets = [], {}
        for m, p in items:
            key = (m.get("audio") or "").strip().lower()
            if key not in buckets:
                buckets[key] = []
                order.append(key)
            buckets[key].append((m, p))

        outer = ttk.Frame(self.window)
        outer.place(x=8, y=8, width=724, height=600)

        used_folders = set()
        numeric_taken = set()

        def unique_default(title):
            base = compress_folder_name(title)
            cand, i = base, 2
            while cand.lower() in used_folders:
                cand = "%s_%d" % (base, i)
                i += 1
            used_folders.add(cand.lower())
            return cand

        def next_number():
            root = self.songs_dir or "."
            name = next_numeric_folder(root, numeric_taken)
            numeric_taken.add(name)
            return name

        if len(order) > 1:
            holder = ttk.Notebook(outer)
            holder.pack(fill="both", expand=True)
            for key in order:
                items_a = buckets[key]
                tab = AudioTab(holder, items_a, items_a[0][0]["title"], next_number())
                tab.number_default = tab.folder_var.get()
                holder.add(tab.frame, text=(items_a[0][0].get("audio") or "无音频"))
                self.tabs.append(tab)
        else:
            items_a = buckets[order[0]]
            tab = AudioTab(outer, items_a, items_a[0][0]["title"], next_number())
            tab.number_default = tab.folder_var.get()
            tab.frame.pack(fill="both", expand=True)
            self.tabs.append(tab)

        bar = ttk.Frame(self.window)
        bar.place(x=8, y=614, width=724, height=40)
        self.ok = ttk.Button(bar, text="确定", command=self.on_ok, state="disabled")
        self.ok.pack(side="right")
        ttk.Button(bar, text="取消", command=self.on_cancel).pack(side="right", padx=8)
        self.summary = ttk.Label(bar, text="")
        self.summary.pack(side="left")

        for tab in self.tabs:
            tab.lv_vars[0].trace_add("write", lambda *a: self.refresh_state())
            tab.lv_vars[1].trace_add("write", lambda *a: self.refresh_state())
            tab.lv_vars[2].trace_add("write", lambda *a: self.refresh_state())
        self.refresh_state()

        self.window.geometry("740x664")
        self.center(parent)
        self.window.grab_set()
        self.window.focus_force()

    def center(self, parent):
        try:
            self.window.update_idletasks()
            w, h = 740, 664
            x = parent.winfo_rootx() + (parent.winfo_width() - w) // 2
            y = parent.winfo_rooty() + (parent.winfo_height() - h) // 2
            self.window.geometry("%dx%d+%d+%d" % (w, h, max(x, 0), max(y, 0)))
        except Exception:
            pass

    def refresh_state(self):
        ready, parts = 0, []
        for tab in self.tabs:
            ok = tab.validate()
            res = tab.result()
            if ok and res:
                ready += 1
                parts.append("%s → %s（%d 档）" % (res["folder"], res["name"], len(res["picks"])))
        self.summary.configure(text="；".join(parts))
        self.ok.configure(state=("normal" if ready else "disabled"))

    def on_ok(self):
        out = []
        for tab in self.tabs:
            res = tab.result()
            if res:
                out.append(res)
        if not out:
            return
        self.result_data = out
        self.window.grab_release()
        self.window.destroy()

    def on_cancel(self):
        self.result_data = None
        self.window.grab_release()
        self.window.destroy()

    def show(self):
        self.window.wait_window()
        return self.result_data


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
        self.files = []

        top = ttk.Frame(root, padding=(8, 8, 8, 2))
        top.pack(fill="x")
        ttk.Label(top, text="游戏目录").pack(side="left")
        ttk.Entry(top, textvariable=self.game_var, width=62).pack(side="left", padx=6)
        ttk.Button(top, text="自动检测", command=self.detect).pack(side="left")
        ttk.Button(top, text="浏览…", command=self.pick_game).pack(side="left", padx=4)
        ttk.Button(top, text="刷新", command=self.refresh).pack(side="left")

        self.global_auto = tk.BooleanVar(value=False)
        ttk.Checkbutton(top, text="全局自动演奏", variable=self.global_auto,
                        command=self.apply_global_auto).pack(side="left", padx=10)

        self.status = ttk.Label(root, textvariable=self.status_var, padding=(10, 0, 8, 6))
        self.status.pack(fill="x")

        body = ttk.PanedWindow(root, orient="horizontal")
        body.pack(fill="both", expand=True, padx=8)

        left = ttk.Frame(body)
        body.add(left, weight=3)
        ttk.Label(left, text="已安装的自制曲").pack(anchor="w")
        cols = ("folder", "title", "diffs")
        self.tree = ttk.Treeview(left, columns=cols, show="headings", height=14)
        for c, w, t in (("folder", 130, "文件夹"), ("title", 300, "曲名"), ("diffs", 70, "难度")):
            self.tree.heading(c, text=t)
            self.tree.column(c, width=w, anchor="w")
        self.tree.pack(fill="both", expand=True, pady=4)
        self.tree.bind("<<TreeviewSelect>>", lambda e: self.on_select())
        self.tree.bind("<Double-1>", lambda e: self.open_folder())

        lb = ttk.Frame(left)
        lb.pack(fill="x")
        ttk.Button(lb, text="打开文件夹", command=self.open_folder).pack(side="left")
        ttk.Button(lb, text="刷新列表", command=self.refresh).pack(side="left", padx=6)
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
        ttk.Label(opts, text="默认 lv").grid(row=1, column=0, sticky="w")
        ttk.Entry(opts, textvariable=self.lv_var, width=8).grid(row=1, column=1, sticky="w", padx=4)
        ttk.Label(opts, text="每个曲目 = 1 个音频 + 最多 3 个难度，多出来的难度会拆成多首",
                  foreground="#666", justify="left").grid(row=3, column=0, columnspan=2, sticky="w", pady=(6, 0))
        opts.columnconfigure(1, weight=1)
        ttk.Button(right, text="导入到游戏", command=self.do_import).pack(fill="x", pady=4)

        self.log = tk.Text(root, height=7)
        self.log.pack(fill="x", padx=8, pady=(0, 8))

        if not normalize_game_dir(self.game_var.get()):
            self.detect()
        else:
            self.set_status(self.game_var.get(), "上次使用的目录")
        self.refresh()

    # ---------- autoplay ----------
    def autoplay_marker(self):
        g = self.game_dir()
        return os.path.join(g, "Mods", "LoveWMC", "autoplay_all.txt") if g else ""

    def apply_global_auto(self):
        p = self.autoplay_marker()
        if not p:
            return
        try:
            os.makedirs(os.path.dirname(p), exist_ok=True)
            if self.global_auto.get():
                open(p, "w").close()
                self.logline("全局自动演奏：开启（所有曲目）")
            elif os.path.exists(p):
                os.remove(p)
                self.logline("全局自动演奏：关闭")
        except Exception as e:
            self.logline("切换全局自动演奏失败：%s" % e)

    def sync_global_auto(self):
        p = self.autoplay_marker()
        try:
            self.global_auto.set(bool(p) and os.path.exists(p))
        except Exception:
            pass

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
        self.sync_global_auto()
        if not os.path.isdir(d):
            return
        for name in sorted(os.listdir(d)):
            p = os.path.join(d, name)
            if not os.path.isdir(p):
                continue
            datas = sorted(f for f in os.listdir(p) if f.lower().startswith("data_") and f.lower().endswith(".txt"))
            hdr = read_header(os.path.join(p, datas[0])) if datas else {}
            iid = self.tree.insert("", "end", values=(name, hdr.get("name", ""), len(datas)))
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

        # one dialog per chart set (same title + artist)
        sets = {}
        for p in self.files:
            m = osu_meta(p)
            key = (m["title"].strip().lower(), m["artist"].strip().lower())
            sets.setdefault(key, []).append((m, p))

        CRLF = chr(13) + chr(10)
        made = 0
        for key, items in sets.items():
            items.sort(key=lambda x: x[0]["notes"])
            title = items[0][0]["title"]
            picker = DifficultyPicker(self.root, "导入 - %s" % title, items, songs)
            plan = picker.show()
            if not plan:
                self.logline("跳过：%s" % title)
                continue

            for song in plan:
                folder = unique_folder(songs, song["folder"])
                dest = os.path.join(songs, folder)
                os.makedirs(dest, exist_ok=True)

                n = 0
                first_meta, first_path = song["picks"][0][1]
                for out_slot, (slot, (m, p), lv) in enumerate(song["picks"]):
                    a = argparse.Namespace(name=song["name"], composer=m["artist"],
                                           chart=m["creator"], lv=str(lv),
                                           difficulty=str(out_slot + 1), music="test", plot=None)
                    text, n = osu2lwmc.convert(osu2lwmc.parse_osu(p), a)
                    out_path = os.path.join(dest, "data_0%d.txt" % (out_slot + 1))
                    with open(out_path, "w", encoding="utf-8", newline=CRLF) as f:
                        f.write(text)

                src_dir = os.path.dirname(first_path)
                audio_name = first_meta.get("audio") or ""
                if audio_name:
                    src = os.path.join(src_dir, audio_name)
                    if os.path.isfile(src):
                        shutil.copyfile(src, os.path.join(dest, "audio" + os.path.splitext(src)[1].lower()))
                    else:
                        self.logline("警告：找不到音频 %s" % audio_name)
                bg_name = first_meta.get("bg") or ""
                if bg_name:
                    src = os.path.join(src_dir, bg_name)
                    if os.path.isfile(src) and os.path.splitext(src)[1].lower() in (".png", ".jpg", ".jpeg"):
                        ext = ".png" if src.lower().endswith(".png") else ".jpg"
                        shutil.copyfile(src, os.path.join(dest, "bg" + ext))

                made += 1
                versions = " / ".join("%s(LV%s)" % (x[1][0].get("version") or "?", x[2]) for x in song["picks"])
                self.logline("OK %s：%s，%d 个难度（%s），%d 音符，音频 %s" % (
                    folder, song["name"], len(song["picks"]), versions, n, audio_name or "无"))

        if made:
            save_cfg({"game": self.game_var.get().strip(), "lv": self.lv_var.get()})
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
