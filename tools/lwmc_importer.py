#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""LoveWMC 自制谱导入器：osu!mania .osu -> 游戏曲目文件夹。

依赖：标准库 tkinter（Python 3 自带）。
"""
import os, sys, json, shutil, argparse, tkinter as tk
from tkinter import filedialog, messagebox, ttk

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import osu2lwmc  # noqa: E402

CFG = os.path.join(HERE, "lwmc_importer.json")
DEFAULT_GAME = r"D:\Program Files (x86)\Steam\steamapps\common\LoveWMC Demo\game"
BAD = '<>:"/\\|?*'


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
        root.geometry("880x620")
        cfg = load_cfg()
        self.game_var = tk.StringVar(value=cfg.get("game", DEFAULT_GAME))
        self.lv_var = tk.StringVar(value=cfg.get("lv", "15"))
        self.folder_var = tk.StringVar()
        self.auto_var = tk.BooleanVar(value=False)
        self.three_var = tk.BooleanVar(value=False)
        self.files = []

        top = ttk.Frame(root, padding=8)
        top.pack(fill="x")
        ttk.Label(top, text="游戏目录").pack(side="left")
        ttk.Entry(top, textvariable=self.game_var, width=70).pack(side="left", padx=6)
        ttk.Button(top, text="浏览", command=self.pick_game).pack(side="left")
        ttk.Button(top, text="刷新", command=self.refresh).pack(side="left", padx=6)


        row2 = ttk.Frame(root, padding=(8, 0, 8, 4))
        row2.pack(fill="x")
        self.global_auto = tk.BooleanVar(value=False)
        ttk.Checkbutton(row2, text="全局自动演奏（所有曲目，含内置曲）", variable=self.global_auto,
                        command=self.apply_global).pack(side="left")
        self.global_hint = tk.StringVar(value="")
        ttk.Label(row2, textvariable=self.global_hint, foreground="#666").pack(side="left", padx=10)

        body = ttk.PanedWindow(root, orient="horizontal")
        body.pack(fill="both", expand=True, padx=8)

        left = ttk.Frame(body)
        body.add(left, weight=3)
        ttk.Label(left, text="已安装的自制曲").pack(anchor="w")
        cols = ("folder", "title", "diffs", "auto")
        self.tree = ttk.Treeview(left, columns=cols, show="headings", height=14)
        for c, w, t in (("folder", 110, "文件夹"), ("title", 230, "曲名"), ("diffs", 60, "难度"), ("auto", 70, "自动演奏")):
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
        self.file_list = tk.Listbox(right, height=8)
        self.file_list.pack(fill="both", expand=True, pady=4)

        opts = ttk.LabelFrame(right, text="选项", padding=8)
        opts.pack(fill="x", pady=6)
        ttk.Label(opts, text="文件夹名").grid(row=0, column=0, sticky="w")
        ttk.Entry(opts, textvariable=self.folder_var).grid(row=0, column=1, sticky="ew", padx=4)
        ttk.Label(opts, text="等级 lv").grid(row=1, column=0, sticky="w")
        ttk.Entry(opts, textvariable=self.lv_var, width=8).grid(row=1, column=1, sticky="w", padx=4)
        ttk.Checkbutton(opts, text="生成三个难度槽（CASUAL/HARD/MEGA）", variable=self.three_var).grid(row=2, column=0, columnspan=2, sticky="w")
        ttk.Checkbutton(opts, text="开启自动演奏", variable=self.auto_var).grid(row=3, column=0, columnspan=2, sticky="w")
        opts.columnconfigure(1, weight=1)
        ttk.Button(right, text="导入到游戏", command=self.do_import).pack(fill="x", pady=4)

        self.log = tk.Text(root, height=7)
        self.log.pack(fill="x", padx=8, pady=(0, 8))
        self.refresh()

    # ---------- helpers ----------
    def global_marker(self):
        return os.path.join(self.game_var.get().strip(), "Mods", "LoveWMC", "autoplay_all.txt")

    def apply_global(self):
        p = self.global_marker()
        on = bool(self.global_auto.get())
        try:
            if on:
                open(p, "w").close()
                self.global_hint.set("已开启：所有曲目自动演奏")
                self.logline("全局自动演奏：开启（所有曲目）")
            elif os.path.exists(p):
                os.remove(p)
                self.global_hint.set("未开启：正常手动游玩")
                self.logline("全局自动演奏：关闭")
        except Exception as e:
            self.logline("全局开关失败：%s" % e)

    def songs_dir(self):
        return os.path.join(self.game_var.get().strip(), "Mods", "LoveWMC", "songs")

    def logline(self, s):
        self.log.insert("end", s + "\n")
        self.log.see("end")

    def pick_game(self):
        p = filedialog.askdirectory(title="选择游戏根目录（含 LoveWMC.exe）")
        if p:
            self.game_var.set(p)
            self.refresh()

    def refresh(self):
        keep = self.selected()
        save_cfg({"game": self.game_var.get().strip(), "lv": self.lv_var.get()})
        for i in self.tree.get_children():
            self.tree.delete(i)
        try:
            on = os.path.exists(self.global_marker())
            self.global_auto.set(on)
            self.global_hint.set("已开启：所有曲目自动演奏" if on else "未开启：正常手动游玩")
        except Exception:
            pass
        d = self.songs_dir()
        if not os.path.isdir(d):
            self.logline("找不到曲目目录：" + d)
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
        if not f:
            messagebox.showinfo("提示", "先选一首曲子")
            return
        p = os.path.join(self.songs_dir(), f, "autoplay.txt")
        if os.path.exists(p):
            os.remove(p)
            self.logline("自动演奏：关闭 " + f)
        else:
            open(p, "w").close()
            self.logline("自动演奏：开启 " + f)
        self.refresh()

    def open_folder(self):
        f = self.selected()
        if f:
            os.startfile(os.path.join(self.songs_dir(), f))

    def delete_song(self):
        f = self.selected()
        if not f:
            return
        if messagebox.askyesno("删除", "确定删除 %s ？" % f):
            shutil.rmtree(os.path.join(self.songs_dir(), f), ignore_errors=True)
            self.logline("已删除 " + f)
            self.refresh()

    def pick_osu(self):
        files = filedialog.askopenfilenames(title="选择 .osu", filetypes=[("osu 谱面", "*.osu")])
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
                self.file_list.insert("end", "%s [%s] %d 音符" % (m["title"], m["creator"], m["notes"]))
            except Exception as e:
                self.file_list.insert("end", "%s (解析失败: %s)" % (os.path.basename(p), e))
        if self.files and not self.folder_var.get().strip():
            try:
                self.folder_var.set(sanitize(osu_meta(self.files[0])["title"]))
            except Exception:
                pass

    # ---------- import ----------
    def do_import(self):
        if not self.files:
            messagebox.showinfo("提示", "先选 .osu 文件")
            return
        songs = self.songs_dir()
        if not os.path.isdir(songs):
            messagebox.showerror("错误", "曲目目录不存在：" + songs)
            return
        base = sanitize(self.folder_var.get().strip() or "song")
        lv = self.lv_var.get().strip() or "15"
        made = 0
        for idx, p in enumerate(self.files):
            try:
                m = osu_meta(p)
                folder = base if idx == 0 else "%s_%d" % (base, idx + 1)
                dest = os.path.join(songs, folder)
                os.makedirs(dest, exist_ok=True)
                slots = (1, 2, 3) if self.three_var.get() else (3,)
                n = 0
                for slot in slots:
                    a = argparse.Namespace(name=m["title"], composer=m["artist"], chart=m["creator"],
                                           lv=lv, difficulty=str(slot), music="test", plot=None)
                    text, n = osu2lwmc.convert(osu2lwmc.parse_osu(p), a)
                    with open(os.path.join(dest, "data_0%d.txt" % slot), "w", encoding="utf-8", newline="\r\n") as f:
                        f.write(text)
                src_dir = os.path.dirname(p)
                if m["audio"]:
                    src = os.path.join(src_dir, m["audio"])
                    if os.path.isfile(src):
                        shutil.copyfile(src, os.path.join(dest, "audio" + os.path.splitext(src)[1].lower()))
                if m["bg"]:
                    src = os.path.join(src_dir, m["bg"])
                    if os.path.isfile(src) and os.path.splitext(src)[1].lower() in (".png", ".jpg", ".jpeg"):
                        ext = ".png" if src.lower().endswith(".png") else ".jpg"
                        shutil.copyfile(src, os.path.join(dest, "bg" + ext))
                ap = os.path.join(dest, "autoplay.txt")
                if self.auto_var.get():
                    open(ap, "w").close()
                elif os.path.exists(ap):
                    os.remove(ap)
                made += 1
                self.logline("OK %s: %s / %s / %s，%d 音符" % (folder, m["title"], m["artist"], m["creator"], n))
            except Exception as e:
                self.logline("FAIL %s: %s" % (os.path.basename(p), e))
        if made:
            self.refresh()
            self.logline("完成，共 %d 首。重启游戏后生效。" % made)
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
