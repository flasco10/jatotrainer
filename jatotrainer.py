#!/usr/bin/env python3
"""
jatotrainer - generate several rates of an osu!mania map at once,
with a custom difficulty-name format. Scans your Songs folder automatically.
"""
import json
import hashlib
import math
import tempfile
import os
import queue
import re
import shutil
import subprocess
import sys
import threading
import time
import urllib.request
import webbrowser
from concurrent.futures import ThreadPoolExecutor
import tkinter as tk
from tkinter import filedialog, ttk

from ffmpeg_setup import DOWNLOAD_URL, EXE_NAME, install_ffmpeg, managed_ffmpeg_path
import ln_transform
import osu_db
import updater

import customtkinter as ctk
from PIL import Image, ImageDraw, ImageFont, ImageOps, ImageTk

APP_NAME = "jatotrainer"
GEN_TAG = "mmr-gen"  # added to Tags so generated maps are hidden from the list
CONFIG_PATH = os.path.join(os.path.expanduser("~"), ".mania_multirate.json")
AUDIO_CACHE_PATH = os.path.join(os.path.expanduser("~"), ".mania_multirate_audio_cache.json")
AUDIO_CACHE_LOCK = threading.RLock()
CACHE_PATH = os.path.join(os.path.expanduser("~"), ".mania_multirate_cache.json")

ACCENT = "#4387ff"
ACCENT_HOVER = "#6576ef"
BG_PANEL = "#0f1320"
BG_MAIN = "#080a12"

LIST_LIMIT = 3000  # max rows shown in the list (search/auto-select narrows it)
# Shown in the header; keep in step with the installer default in installer.iss.
APP_VERSION = "1.6.2"
DEFAULT_FORMAT = "{diff} ({rate}x)"
# osu! ranking criteria cap MP3 at 192 kbps; higher bitrates bloat uploads past Bancho's size limit.
DEFAULT_BITRATE = 192
BITRATES = (128, 192, 256, 320)
FORMAT_PRESETS = [
    "{diff} x{rate} [{bpm}]",
    "{diff} x{rate}",
    "{diff} ({rate}x)",
    "{diff} {rate}x",
    "{rate}x {diff}",
    "{diff} [{bpm} BPM]",
    "{diff} - {rate}x ({bpm}bpm)",
    "{diff} {pct}%",
]
QUICK_RATES = [f"{x / 100:g}" for x in range(80, 201, 5) if x != 100]  # 0.8 ... 2.0 in 0.05 steps (1.0 = original)


# --------------------------------------------------------------------------- #
# Config / ffmpeg / Songs folder discovery
# --------------------------------------------------------------------------- #
def load_json(path, default):
    try:
        with open(path, "r", encoding="utf-8") as f:
            return json.load(f)
    except Exception:
        return default


def save_json(path, data):
    try:
        with open(path, "w", encoding="utf-8") as f:
            json.dump(data, f)
    except Exception:
        pass


def open_folder(path):
    """Open `path` (or its parent directory if it is a file) in the system file manager."""
    if not path:
        return False
    target = os.path.abspath(str(path))
    if os.path.isfile(target):
        target = os.path.dirname(target)
    if not os.path.isdir(target):
        return False
    try:
        if sys.platform == "win32":
            os.startfile(target)
        elif sys.platform == "darwin":
            subprocess.Popen(["open", target])
        else:
            subprocess.Popen(["xdg-open", target])
        return True
    except OSError:
        return False


def find_ffmpeg():
    here = os.path.dirname(os.path.abspath(sys.executable if getattr(sys, "frozen", False) else __file__))
    for p in (os.path.join(here, "ffmpeg.exe"), os.path.join(here, "build-tools", "audio", "ffmpeg.exe"),
              os.path.join(here, "ffmpeg"), str(managed_ffmpeg_path())):
        if os.path.isfile(p):
            return p
    p = shutil.which("ffmpeg")
    if p:
        return p
    return None


def _running_osu_dir():
    """Folder of the running osu!.exe (Windows only)."""
    if sys.platform != "win32":
        return None
    try:
        import ctypes
        from ctypes import wintypes
        found = []

        @ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)
        def cb(hwnd, _):
            n = ctypes.windll.user32.GetWindowTextLengthW(hwnd)
            if n:
                buf = ctypes.create_unicode_buffer(n + 1)
                ctypes.windll.user32.GetWindowTextW(hwnd, buf, n + 1)
                if buf.value.startswith("osu!"):
                    pid = wintypes.DWORD()
                    ctypes.windll.user32.GetWindowThreadProcessId(hwnd, ctypes.byref(pid))
                    h = ctypes.windll.kernel32.OpenProcess(0x1000, False, pid.value)
                    if h:
                        size = wintypes.DWORD(1024)
                        pbuf = ctypes.create_unicode_buffer(1024)
                        if ctypes.windll.kernel32.QueryFullProcessImageNameW(h, 0, pbuf, ctypes.byref(size)):
                            if os.path.basename(pbuf.value).lower() == "osu!.exe":
                                found.append(os.path.dirname(pbuf.value))
                        ctypes.windll.kernel32.CloseHandle(h)
            return True

        ctypes.windll.user32.EnumWindows(cb, 0)
        return found[0] if found else None
    except Exception:
        return None


def _registry_osu_dir():
    if sys.platform != "win32":
        return None
    try:
        import winreg
        with winreg.OpenKey(winreg.HKEY_CLASSES_ROOT, r"osu\shell\open\command") as k:
            cmd = winreg.QueryValue(k, None)
        m = re.match(r'\s*"?([^"]+?osu!\.exe)', cmd, re.I)
        return os.path.dirname(m.group(1)) if m else None
    except Exception:
        return None


def songs_from_root(root):
    """Given an osu! install folder, return its Songs folder (honours BeatmapDirectory)."""
    songs = os.path.join(root, "Songs")
    try:
        for fn in os.listdir(root):
            if fn.startswith("osu!.") and fn.endswith(".cfg"):
                with open(os.path.join(root, fn), "r", encoding="utf-8", errors="ignore") as f:
                    for line in f:
                        m = re.match(r"\s*BeatmapDirectory\s*=\s*(.+?)\s*$", line)
                        if m:
                            d = m.group(1).strip().strip('"')
                            songs = d if os.path.isabs(d) else os.path.join(root, d)
    except Exception:
        pass
    return songs if os.path.isdir(songs) else None


def normalize_songs_dir(d):
    """If the user picked the osu! folder instead of Songs, descend into it."""
    if not d:
        return d
    sub = songs_from_root(d)
    if sub and not any(f.lower().endswith(".osu") for f in os.listdir(d)):
        # only treat as install root if it looks like one
        if os.path.isfile(os.path.join(d, "osu!.exe")) or os.path.isdir(os.path.join(d, "Songs")):
            return sub
    return d


def find_songs_folder():
    """osu!stable Songs folder: running process -> registry -> common locations -> drive scan."""
    roots = []
    for r in (_running_osu_dir(), _registry_osu_dir()):
        if r:
            roots.append(r)
    local = os.environ.get("LOCALAPPDATA")
    if local:
        roots.append(os.path.join(local, "osu!"))
    for env in ("ProgramFiles", "ProgramFiles(x86)"):
        if os.environ.get(env):
            roots.append(os.path.join(os.environ[env], "osu!"))
    roots.append(os.path.expanduser("~/osu!"))
    if sys.platform == "win32":
        for letter in "CDEFGHIJKLMNOPQRSTUVWXYZ":
            for sub in ("osu!", r"Games\osu!", "osu", r"Program Files\osu!"):
                roots.append(f"{letter}:\\{sub}")
    seen = set()
    for root in roots:
        if root in seen or not os.path.isdir(root):
            continue
        seen.add(root)
        songs = songs_from_root(root)
        if songs:
            return songs
    return None


def lazer_detected():
    base = os.environ.get("APPDATA")
    return bool(base and os.path.isfile(os.path.join(base, "osu", "client.realm")))


def osu_window_title():
    """Title of the running osu! stable window (Windows only), else None."""
    if sys.platform != "win32":
        return None
    import ctypes
    from ctypes import wintypes
    titles = []

    @ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)
    def cb(hwnd, _):
        n = ctypes.windll.user32.GetWindowTextLengthW(hwnd)
        if n:
            buf = ctypes.create_unicode_buffer(n + 1)
            ctypes.windll.user32.GetWindowTextW(hwnd, buf, n + 1)
            if buf.value.startswith("osu!"):
                titles.append(buf.value)
        return True

    ctypes.windll.user32.EnumWindows(cb, 0)
    for t in titles:
        if " - " in t:
            return t
    return None


# --------------------------------------------------------------------------- #
# tosu / gosumemory client (reads the map selected in osu! via its local API)
# --------------------------------------------------------------------------- #
TOSU_URLS = ("http://127.0.0.1:24050/json/v2", "http://127.0.0.1:24050/json")


def fetch_tosu():
    """Return the parsed JSON from a running tosu/gosumemory, or None."""
    for url in TOSU_URLS:
        try:
            with urllib.request.urlopen(url, timeout=0.8) as r:
                return json.loads(r.read().decode("utf-8", "ignore"))
        except Exception:
            continue
    return None


def current_selection():
    """Use the bundled reader, then tosu/gosumemory or the gameplay title."""
    from piotrekol_reader import reader
    selected = reader.poll()
    if selected:
        return selected
    selected = extract_selection(fetch_tosu())
    if selected:
        return selected
    match = re.match(r"^osu!\s*-\s*(.+?) - (.+) \[(.+)\]\s*$", osu_window_title() or "")
    if match:
        artist, title, version = match.groups()
        return dict(path=None,folder=None,file=None,songs=None,bid=0,artist=artist,title=title,
                    mapper=None,version=version,md5=None)
    return None


def _g(d, *keys):
    for k in keys:
        if not isinstance(d, dict):
            return None
        d = d.get(k)
    return d


def extract_selection(data):
    """Normalise tosu v2 / v1(gosumemory) JSON into a small dict."""
    if not isinstance(data, dict):
        return None
    sel = dict(path=None, folder=None, file=None, songs=None, bid=0, artist=None, title=None,
               mapper=None, version=None, md5=None)
    # v2
    sel["path"] = _g(data, "directPath", "beatmapFile")
    sel["folder"] = _g(data, "folders", "beatmap")
    sel["file"] = _g(data, "files", "beatmap")
    sel["songs"] = _g(data, "folders", "songs")
    bm = data.get("beatmap") if isinstance(data.get("beatmap"), dict) else {}
    sel["bid"] = bm.get("id") or 0
    sel["artist"], sel["title"] = bm.get("artist"), bm.get("title")
    sel["mapper"], sel["version"] = bm.get("mapper"), bm.get("version")
    sel["md5"] = bm.get("checksum") or bm.get("md5")
    # v1 / gosumemory
    bm1 = _g(data, "menu", "bm")
    if isinstance(bm1, dict):
        sel["folder"] = sel["folder"] or _g(bm1, "path", "folder")
        sel["file"] = sel["file"] or _g(bm1, "path", "file")
        sel["bid"] = sel["bid"] or bm1.get("id") or 0
        sel["md5"] = sel["md5"] or bm1.get("md5") or bm1.get("checksum")
        md = bm1.get("metadata") or {}
        sel["artist"] = sel["artist"] or md.get("artist")
        sel["title"] = sel["title"] or md.get("title")
        sel["mapper"] = sel["mapper"] or md.get("mapper")
        sel["version"] = sel["version"] or md.get("difficulty")
        sel["songs"] = sel["songs"] or _g(data, "settings", "folders", "songs")
    if not (sel["path"] or sel["file"] or sel["bid"] or (sel["title"] and sel["version"])):
        return None
    return sel


def _norm(p):
    return os.path.normcase(os.path.normpath(p)) if p else ""


def _simp(x):
    return re.sub(r"[\W_]+", "", (x or "").casefold())


def file_md5(path):
    try:
        import hashlib
        with open(path, "rb") as f:
            return hashlib.md5(f.read()).hexdigest()
    except Exception:
        return None


def _pick(hits, sel):
    """Several candidates? Use the beatmap hash from osu! to find the exact file."""
    if len(hits) > 1 and sel.get("md5") and isinstance(sel["md5"], str) and len(sel["md5"]) == 32:
        exact = [m for m in hits if file_md5(m["path"]) == sel["md5"].lower()]
        if exact:
            return exact
    return hits


def match_selection(maps, sel, songs_dir):
    """Find the indexed map for tosu's selection. Returns (map or None, n_candidates)."""
    if not sel:
        return None, 0
    by_path = {_norm(m["path"]): m for m in maps}
    cands = []
    if sel["path"]:
        cands.append(sel["path"])
    if sel["file"] and sel["folder"]:
        for base in (sel["songs"], songs_dir):
            if base:
                cands.append(os.path.join(base, sel["folder"], sel["file"]))
        if os.path.isabs(sel["folder"]):
            cands.append(os.path.join(sel["folder"], sel["file"]))
    for c in cands:
        m = by_path.get(_norm(c))
        if m:
            return m, 1
    if sel["file"]:  # same filename (in a folder of the same name, if known)
        hits = [m for m in maps if os.path.basename(m["path"]).lower() == str(sel["file"]).lower()
                and (not sel["folder"] or os.path.basename(os.path.dirname(m["path"])).lower() == str(sel["folder"]).lower())]
        hits = _pick(hits, sel)
        if hits:
            return hits[0], len(hits)
    if sel["bid"]:
        hits = _pick([m for m in maps if m.get("bid") == sel["bid"]], sel)
        if hits and len(hits) == 1:
            return hits[0], 1
    # metadata: title + difficulty must match; artist / mapper / id raise the score
    ver, title = _simp(sel["version"]), _simp(sel["title"])
    if ver and title:
        scored = []
        for m in maps:
            if _simp(m["version"]) == ver and _simp(m["title"]) == title:
                score = (2 if sel["artist"] and _simp(m["artist"]) == _simp(sel["artist"]) else 0) \
                    + (1 if sel["mapper"] and _simp(m["creator"]) == _simp(sel["mapper"]) else 0) \
                    + (3 if sel["bid"] and m.get("bid") == sel["bid"] else 0) \
                    + (0 if m.get("gen") else 0.5)
                scored.append((score, m))
        if scored:
            best = max(s_ for s_, _ in scored)
            top = _pick([m for s_, m in scored if s_ == best], sel)
            return top[0], len(top)
    return None, 0


# --------------------------------------------------------------------------- #
# .osu parsing
# --------------------------------------------------------------------------- #
def kv(lines, key):
    for l in lines:
        if l.startswith(key + ":"):
            return l.split(":", 1)[1].strip()
    return None


def set_kv(lines, key, value):
    for i, l in enumerate(lines):
        if l.startswith(key + ":"):
            lines[i] = f"{key}: {value}" if key in ("AudioFilename", "PreviewTime") else f"{key}:{value}"
            return
    lines.append(f"{key}:{value}")


def fmt_rate(r):
    return repr(float(r)).removesuffix(".0")


def main_bpm(timing):
    for l in timing:
        p = l.split(",")
        if len(p) >= 2:
            try:
                beat = float(p[1])
            except ValueError:
                continue
            unin = p[6].strip() != "0" if len(p) > 6 else beat > 0
            if unin and beat > 0:
                return 60000.0 / beat
    return 0.0


_HEADER_SECTIONS = ("General", "Metadata", "Difficulty")


def read_header_info(path):
    """Fast scan: returns dict for mania maps, None otherwise.

    Stops as soon as the header sections and the first uninherited timing point are
    known, so long storyboards, SV sections and hit objects are never read.
    """
    section, seen = None, set()
    lines = {"General": [], "Metadata": [], "Difficulty": [], "TimingPoints": []}
    with open(path, "r", encoding="utf-8-sig", errors="ignore") as f:
        for line in f:
            line = line.rstrip("\r\n")
            if line[:1] == "[":
                m = re.match(r"^\[(.+)\]\s*$", line)
                if m:
                    if section == "General" and kv(lines["General"], "Mode") != "3":
                        return None  # not osu!mania; skip the rest of the file
                    section = m.group(1)
                    seen.add(section)
                    if section == "HitObjects":
                        break
                    continue
            target = lines.get(section)
            if target is None:
                continue
            target.append(line)
            # main_bpm only needs the first uninherited point; the header is already complete.
            if section == "TimingPoints" and seen.issuperset(_HEADER_SECTIONS) and main_bpm([line]):
                break
    general, meta, diff, timing = lines["General"], lines["Metadata"], lines["Difficulty"], lines["TimingPoints"]
    if kv(general, "Mode") != "3":
        return None
    tags = kv(meta, "Tags") or ""
    return dict(
        gen=GEN_TAG in tags.split(),
        path=path,
        artist=kv(meta, "Artist") or "?",
        title=kv(meta, "Title") or "?",
        creator=kv(meta, "Creator") or "?",
        version=kv(meta, "Version") or "?",
        bid=int(kv(meta, "BeatmapID") or 0) if (kv(meta, "BeatmapID") or "0").lstrip("-").isdigit() else 0,
        keys=int(float(kv(diff, "CircleSize") or 4)),
        od=kv(diff, "OverallDifficulty") or "?",
        bpm=int(round(main_bpm(timing))),
    )


def _read_header_safe(path):
    try:
        return read_header_info(path), False
    except Exception:
        return None, True


def _osu_db_entries(songs_dir):
    """osu!.db entries keyed by normalized chart path; empty if osu!.db is missing or unreadable."""
    candidates = [os.path.join(os.path.dirname(os.path.abspath(songs_dir)), "osu!.db")]
    for find in (_running_osu_dir, _registry_osu_dir):  # a custom Songs folder lives outside osu!
        try:
            root = find()
        except Exception:
            root = None
        if root:
            candidates.append(os.path.join(root, "osu!.db"))
    for db in candidates:
        if os.path.isfile(db):
            try:
                _, entries = osu_db.read_osu_db(db)
            except Exception:
                continue  # unknown or damaged format: fall back to reading the charts
            return {os.path.normcase(os.path.join(songs_dir, m["folder"], m["file"])): m for m in entries}
    return {}


def scan_songs(songs_dir, progress=None):
    """Returns (maps, stats). Looks in Songs/<set>/*.osu, exactly like osu! does."""
    cache = load_json(CACHE_PATH, {})
    if not isinstance(cache, dict):
        cache = {}
    new_cache, found, misses = {}, [], []
    stats = dict(files=0, mania=0, errors=0, folders=0)
    folders = [e.path for e in os.scandir(songs_dir) if e.is_dir()]
    stats["folders"] = len(folders)
    total = len(folders)

    for i, folder in enumerate(folders):
        try:
            # osu! stable only reads Songs/<set>/*.osu, not nested folders
            for e in os.scandir(folder):
                if not (e.is_file() and e.name.lower().endswith(".osu")):
                    continue
                stats["files"] += 1
                st = e.stat()
                signature = [st.st_mtime_ns, st.st_ctime_ns, st.st_size]
                c = cache.get(e.path)
                if isinstance(c, dict) and c.get("signature") == signature and "info" in c and (c["info"] is None or "gen" in c["info"]):
                    new_cache[e.path] = c
                else:
                    new_cache[e.path] = {"signature": signature, "info": None}
                    misses.append(e.path)
                found.append(e.path)
        except OSError:
            stats["errors"] += 1
        if progress and i % 50 == 0:
            progress(i, total)

    # osu! already indexes every chart in osu!.db: one file read instead of thousands of opens.
    # Use an entry only while the chart's write time still matches what osu! recorded.
    if misses:
        indexed = _osu_db_entries(songs_dir)
        unread = []
        for path in misses:
            entry = indexed.get(os.path.normcase(path))
            if entry and osu_db.same_file_time(new_cache[path]["signature"][0], entry["modified"]):
                new_cache[path]["info"] = osu_db.scan_info(entry, path, GEN_TAG)
            else:
                unread.append(path)
        stats["from_osu_db"] = len(misses) - len(unread)
        # Only new or edited charts are parsed; a few threads hide file-open latency without pinning the CPU.
        with ThreadPoolExecutor(max_workers=4) as pool:
            for path, (info, failed) in zip(unread, pool.map(_read_header_safe, unread)):
                new_cache[path]["info"] = info
                stats["errors"] += failed
    maps = []
    for path in found:
        info = new_cache[path]["info"]
        if info:
            maps.append(info)
            if not info.get("gen"):
                stats["mania"] += 1
    # Rewriting the multi-MB cache is most of a repeat scan, so only save real changes.
    if misses or len(new_cache) != len(cache):
        save_json(CACHE_PATH, new_cache)
    return maps, stats


# --------------------------------------------------------------------------- #
# Rate generation (mania)
# --------------------------------------------------------------------------- #
def parse_osu(path):
    with open(path, "r", encoding="utf-8-sig") as f:
        return parse_osu_text(f.read())


def parse_osu_text(text):
    """Parse chart text in memory without platform newline conversion."""
    lines = text.lstrip("\ufeff").splitlines()
    header = lines[0] if lines else "osu file format v14"
    sections, name, cur = [], None, []
    for line in lines[1:]:
        m = re.match(r"^\[(.+)\]\s*$", line)
        if m:
            if name is not None:
                while cur and not cur[-1].strip():
                    cur.pop()
                sections.append((name, cur))
            name, cur = m.group(1), []
        else:
            cur.append(line)
    if name is not None:
        while cur and not cur[-1].strip():
            cur.pop()
        sections.append((name, cur))
    return header, sections


def sec(sections, name):
    for n, l in sections:
        if n == name:
            return l
    return []


def tm(v, rate):
    return str(int(round(float(v) / rate)))


def scale_timing(lines, rate):
    out = []
    for l in lines:
        p = l.split(",")
        if len(p) < 2 or not l.strip():
            out.append(l)
            continue
        p[0] = tm(p[0], rate)
        beat = float(p[1])
        unin = p[6].strip() != "0" if len(p) > 6 else beat > 0
        if unin and beat > 0:
            p[1] = f"{beat / rate:.12g}"
        out.append(",".join(p))
    return out


def scale_events(lines, rate):
    """Scale event and storyboard times, including relative loop/trigger commands."""
    out = []
    for line in lines:
        # Split outside quoted filenames; preserve quotes and indentation.
        p = re.split(r',(?=(?:[^\"]*\"[^\"]*\")*[^\"]*$)', line)
        kind = p[0].strip(" _")
        indices = []
        if line.lstrip().startswith("//"):
            out.append(line)
            continue
        if kind in ("2", "Break"):
            indices = [1, 2]
        elif kind in ("1", "Video", "5", "Sample", "0", "Background"):
            indices = [1]
        elif kind == "L":
            indices = [1]  # loop count is not a timestamp
        elif kind == "T":
            indices = [2, 3]  # trigger name and group number are unchanged
        elif kind in ("F", "M", "MX", "MY", "S", "V", "R", "C", "P"):
            indices = [2, 3]  # easing is unchanged; empty end time is legal
        elif kind in ("Animation", "6"):
            indices = [7]  # frame delay
        for i in indices:
            if i < len(p) and p[i].strip():
                p[i] = tm(p[i], rate)
        out.append(",".join(p))
    return out


def scale_objects(lines, rate):
    out = []
    for l in lines:
        p = l.split(",")
        if len(p) < 5:
            out.append(l)
            continue
        p[2] = tm(p[2], rate)
        typ = int(p[3])
        if typ & 128 and len(p) > 5:  # mania hold: endTime:hitSample
            parts = p[5].split(":", 1)
            parts[0] = tm(parts[0], rate)
            p[5] = ":".join(parts)
        out.append(",".join(p))
    return out


def scale_od(od, rate):
    """Scale OD like DT/HT would (mania 300g window = 64 - 3*OD ms)."""
    w = (64 - 3 * float(od)) / rate
    return round(max(0, min(10, (64 - w) / 3)), 1)


MAX_WINDOWS_PATH = 245  # Leaves headroom below Win32 MAX_PATH (260) for collision suffixes and osu! temp ops.


def safe_name(s):
    return re.sub(r'[<>:"/\\|?*\x00-\x1f]', "", s).rstrip(" .")


def fit_stem(folder, stem, suffix, max_stem=160, fallback_prefix="mmr", fallback_seed=None, max_path=MAX_WINDOWS_PATH):
    """Return a safe filename stem guaranteed to keep `folder/stem+suffix` within `max_path`."""
    folder_len = len(os.path.abspath(str(folder))) + 1
    available = max_path - folder_len - len(suffix)
    budget = min(max_stem, available)
    cleaned = safe_name(stem)
    if budget > 0 and len(cleaned) <= budget:
        return cleaned or fallback_prefix
    if budget >= 20:
        if cleaned.endswith("]") and "[" in cleaned:
            cut = safe_name(cleaned[:budget - 1])
            if "[" in cut:
                return cut + "]"
        return safe_name(cleaned[:budget]) or fallback_prefix
    if folder_len + len(suffix) + 4 > 255:
        raise ValueError("This beatmap folder path is too long for Windows (260-character limit). Move your osu! Songs folder to a shorter path.")
    digest = hashlib.sha256((fallback_seed or stem or fallback_prefix).encode("utf-8")).hexdigest()[:8]
    candidate = f"{fallback_prefix}-{digest}"
    if folder_len + len(candidate) + len(suffix) <= 250:
        return candidate
    return digest[:max(4, 250 - folder_len - len(suffix))]


def format_version(fmt, orig_ver, rate, orig_bpm, od, ln=""):
    text = fmt.format(
        diff=orig_ver, rate=fmt_rate(rate), bpm=int(round(orig_bpm * rate)),
        bpm_orig=int(round(orig_bpm)), od=od, pct=f"{int(round((rate - 1) * 100)):+d}",
        ln=ln,
    )
    if ln and "{ln" not in fmt:
        text = f"{text} [{ln}]"
    return text


def build_rate(header, sections, rate, fmt, scale_od_flag, audio_name=None, od_override=None, hp_override=None,
               ln_mode=ln_transform.DEFAULT_MODE, ln_density=ln_transform.DEFAULT_DENSITY, ln_gap=ln_transform.DEFAULT_GAP):
    ln_mode, ln_density, ln_gap = ln_transform.validate_options(ln_mode, ln_density, ln_gap)
    ln_active = ln_mode != "off"
    validate_rate(rate, allow_original=ln_active)
    is_original_rate = abs(float(rate) - 1.0) < 1e-9
    secs = [(n, list(l)) for n, l in sections]
    gen, meta, diff, timing = sec(secs, "General"), sec(secs, "Metadata"), sec(secs, "Difficulty"), sec(secs, "TimingPoints")
    orig_bpm = main_bpm(timing)
    orig_ver = kv(meta, "Version") or "Unknown"
    audio = kv(gen, "AudioFilename") or "audio.mp3"
    new_audio = audio_name or (audio if is_original_rate else f"{os.path.splitext(audio)[0]}_{fmt_rate(rate)}x.mp3")

    if od_override is not None:
        value = float(od_override)
        if not math.isfinite(value) or not 0 <= value <= 10:
            raise ValueError("OD must be between 0 and 10")
        set_kv(diff, "OverallDifficulty", format(value, "g"))
    elif scale_od_flag and not is_original_rate and kv(diff, "OverallDifficulty") is not None:
        set_kv(diff, "OverallDifficulty", scale_od(kv(diff, "OverallDifficulty"), rate))

    if hp_override is not None:
        value = float(hp_override)
        if not math.isfinite(value) or not 0 <= value <= 10:
            raise ValueError("HP must be between 0 and 10")
        set_kv(diff, "HPDrainRate", format(value, "g"))

    ln_tag = ln_transform.mode_tag(ln_mode, ln_density, ln_gap)
    new_ver = format_version(fmt, orig_ver, rate, orig_bpm, kv(diff, "OverallDifficulty") or "?", ln=ln_tag)
    set_kv(gen, "AudioFilename", new_audio)
    if not is_original_rate:
        prev = kv(gen, "PreviewTime")
        if prev and prev != "-1":
            set_kv(gen, "PreviewTime", tm(prev, rate))
        lead = kv(gen, "AudioLeadIn")
        if lead:
            set_kv(gen, "AudioLeadIn", tm(lead, rate))
    set_kv(meta, "Version", new_ver)
    set_kv(meta, "BeatmapID", "0")
    tags = kv(meta, "Tags") or ""
    set_kv(meta, "Tags", (tags + " " + GEN_TAG).strip())

    editor = sec(secs, "Editor")
    bm = kv(editor, "Bookmarks")
    if bm and not is_original_rate:
        set_kv(editor, "Bookmarks", ",".join(tm(x, rate) for x in bm.split(",") if x.strip()))

    raw_timing = list(timing)
    raw_events = list(sec(secs, "Events"))
    keys = float(kv(diff, "CircleSize") or 4)
    for n, l in secs:
        if n == "TimingPoints":
            if not is_original_rate:
                l[:] = scale_timing(l, rate)
        elif n == "Events":
            if not is_original_rate:
                l[:] = scale_events(l, rate)
        elif n == "HitObjects":
            if ln_active:
                l[:] = ln_transform.transform_hit_objects(
                    l, raw_timing, keys=keys, mode=ln_mode, density=ln_density, gap=ln_gap, event_lines=raw_events
                )
            if not is_original_rate:
                l[:] = scale_objects(l, rate)

    text = header + "\r\n"
    for n, l in secs:
        text += f"\r\n[{n}]\r\n" + "\r\n".join(l) + ("\r\n" if l else "")
    return text, new_ver, audio, new_audio


def validate_rate(rate, allow_original=False):
    if not math.isfinite(rate) or not 0.1 <= rate <= 5 or (not allow_original and rate == 1):
        raise ValueError("Rate must be finite, between 0.1 and 5, and different from 1.")


def rate_filter(rate, pitch):
    """FFmpeg audio filter that plays at `rate` (pitch shifts with speed when `pitch`)."""
    if pitch:
        # Normalize the input before changing its declared sample rate. This
        # gives the requested speed/pitch for both 44.1 and 48 kHz sources.
        return f"aresample=44100,asetrate=44100*{repr(rate)},aresample=44100"
    stages, r = [], rate
    while r > 2.0:
        stages.append("atempo=2.0"); r /= 2.0
    while r < 0.5:
        stages.append("atempo=0.5"); r /= 0.5
    stages.append(f"atempo={repr(r)}")
    return ",".join(stages)


def make_audio(ffmpeg, src, dst, rate, pitch, bitrate=320, allow_original=False):
    if rate != 1 or not allow_original:
        validate_rate(rate)
    if not isinstance(bitrate, int) or not 32 <= bitrate <= 320:
        raise ValueError("MP3 bitrate must be between 32 and 320 kbps")
    flt = rate_filter(rate, pitch)
    cmd = [ffmpeg, "-nostdin", "-y", "-loglevel", "error", "-i", src,
           "-map", "0:a:0", "-vn", "-filter:a", flt,
           "-codec:a", "libmp3lame", "-b:a", f"{bitrate}k", "-ar", "44100",
           "-write_xing", "1", "-f", "mp3", dst]
    flags = 0x08000000 if sys.platform == "win32" else 0
    result = subprocess.run(cmd, capture_output=True, check=False, creationflags=flags)
    if result.returncode:
        raise RuntimeError(result.stderr.decode("utf-8", "replace").strip() or "FFmpeg failed")
    if not os.path.isfile(dst) or os.path.getsize(dst) == 0:
        raise RuntimeError("FFmpeg produced no audio")


def _file_digest(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for block in iter(lambda: f.read(1024 * 1024), b""):
            h.update(block)
    return h.hexdigest()


def _publish_unique(folder, filename, data):
    """Exclusive creation never overwrites a map, even with simultaneous runs."""
    stem, ext = os.path.splitext(filename)
    for n in range(100000):
        candidate = filename if n == 0 else f"{stem} ({n + 1}){ext}"
        path = os.path.join(folder, candidate)
        try:
            f = open(path, "x", encoding="utf-8", newline="")
        except FileExistsError:
            # Exact repeats need no new difficulty, but keep existing bytes.
            with open(path, "r", encoding="utf-8", newline="") as old:
                if old.read() == data:
                    return candidate, False
            continue
        try:
            with f:
                f.write(data)
        except BaseException:
            os.unlink(path)
            raise
        return candidate, True
    raise RuntimeError("Too many output filename collisions")


def _audio_cache_key(path):
    return os.path.normcase(os.path.realpath(os.path.abspath(path)))


def _load_audio_cache():
    records = load_json(AUDIO_CACHE_PATH, {})
    return records if isinstance(records, dict) else {}


def _save_audio_records(updates):
    """Merge and atomically replace the central cache; never silently drop errors."""
    with AUDIO_CACHE_LOCK:
        records = _load_audio_cache()
        records.update(updates)
        directory = os.path.dirname(os.path.abspath(AUDIO_CACHE_PATH))
        fd, temporary = tempfile.mkstemp(prefix=".mmr-cache-", suffix=".json", dir=directory)
        try:
            with os.fdopen(fd, "w", encoding="utf-8") as f:
                json.dump(records, f)
                f.flush()
                os.fsync(f.fileno())
            os.replace(temporary, AUDIO_CACHE_PATH)
        finally:
            if os.path.exists(temporary):
                os.unlink(temporary)


def _verified_audio_record(path, record, identity=None):
    return (isinstance(record, dict) and isinstance(record.get("identity"), str)
            and record["identity"].startswith("mmr-audio-")
            and (identity is None or record["identity"] == identity)
            and os.path.isfile(path) and os.path.getsize(path) > 0
            and record.get("sha256") == _file_digest(path))


def _migrate_audio_sidecars(folder, log):
    """Remove only recognized, verified records after their cache write succeeds."""
    updates, migrated = {}, []
    for name in os.listdir(folder):
        if not name.lower().endswith(".mp3.json"):
            continue
        sidecar = os.path.join(folder, name)
        if os.path.islink(sidecar):
            continue
        record = load_json(sidecar, None)
        audio_path = sidecar[:-5]
        if _verified_audio_record(audio_path, record):
            updates[_audio_cache_key(audio_path)] = record
            migrated.append((sidecar, record))
    if not updates:
        return
    _save_audio_records(updates)
    for sidecar, record in migrated:
        # Leave files that another process/user changed during migration.
        if load_json(sidecar, None) == record:
            try:
                os.unlink(sidecar)
            except OSError as e:
                log(f"        cache migrated; could not remove {os.path.basename(sidecar)}: {e}")
    log(f"        migrated {len(migrated)} audio record(s) to the user cache")


def generate(info, rates, fmt, pitch, od_flag, log, ffmpeg, od_override=None, hp_override=None, result=None, bitrate=DEFAULT_BITRATE,
             ln_mode=ln_transform.DEFAULT_MODE, ln_density=ln_transform.DEFAULT_DENSITY, ln_gap=ln_transform.DEFAULT_GAP):
    ln_mode, ln_density, ln_gap = ln_transform.validate_options(ln_mode, ln_density, ln_gap)
    ln_active = ln_mode != "off"
    path = info["path"]
    folder = os.path.dirname(os.path.abspath(path))
    header, sections = parse_osu(path)
    if kv(sec(sections, "General"), "Mode") != "3":
        raise ValueError("Select an osu!mania map")
    audio = kv(sec(sections, "General"), "AudioFilename")
    if not audio:
        raise ValueError("The source map has no AudioFilename")
    src_a = os.path.join(folder, audio)
    if not os.path.isfile(src_a):
        raise FileNotFoundError(f"Source audio missing: {audio}")
    rates = list(dict.fromkeys(rates))
    for rate in rates:
        validate_rate(rate, allow_original=ln_active)
    has_scaled_rate = any(abs(float(r) - 1.0) >= 1e-9 for r in rates)
    # Stable automatically loads shared .osb files for every difficulty.
    # Scaling that shared file would damage originals; fail rather than
    # silently produce a desynchronized storyboard.
    events = sec(sections, "Events")
    if has_scaled_rate:
        if any(name.lower().endswith(".osb") for name in os.listdir(folder)):
            raise ValueError("External .osb storyboards are not supported safely. "
                             "Use a separate copy of the beatmap set without the .osb file.")
        if any(re.match(r"\s*(?:1|Video)\s*,", line) for line in events):
            raise ValueError("Video playback cannot be rate-scaled by timestamp edits. "
                             "Use a separate copy of the set without its video event.")
        if sec(sections, "Variables") or any("$" in line for line in events):
            raise ValueError("Storyboard variables are not supported; expand them before generating rates.")
    _migrate_audio_sidecars(folder, log)
    audio_records = _load_audio_cache()
    source_hash = _file_digest(src_a)

    def identity_for(rate):
        return f"mmr-audio-v3-cbr{bitrate}:{source_hash}:{repr(rate)}:{bool(pitch)}"

    # MP3 encoding is single-threaded, so start every new rate's encode up front
    # and let the loop below publish them in order as each one finishes.
    pool = ThreadPoolExecutor(max_workers=os.cpu_count() or 1) if (ffmpeg and has_scaled_rate) else None
    jobs = {}

    def start_encode(rate):
        fd, temporary = tempfile.mkstemp(prefix=".mmr-", suffix=".mp3", dir=folder)
        os.close(fd)
        return temporary, pool.submit(make_audio, ffmpeg, src_a, temporary, rate, pitch, bitrate=bitrate)

    try:
        known = {record.get("identity") for record in audio_records.values()}
        if pool:
            jobs = {
                rate: start_encode(rate)
                for rate in rates
                if abs(float(rate) - 1.0) >= 1e-9 and identity_for(rate) not in known
            }
        for rate in rates:
            is_original_rate = abs(float(rate) - 1.0) < 1e-9
            if is_original_rate:
                new_audio = audio
                dst_a = src_a
                text, ver, _, _ = build_rate(
                    header, sections, rate, fmt, od_flag, new_audio, od_override, hp_override,
                    ln_mode=ln_mode, ln_density=ln_density, ln_gap=ln_gap,
                )
                log("        using original audio")
            else:
                identity = identity_for(rate)
                original_stem = os.path.splitext(re.split(r"[/\\]", audio)[-1])[0]
                rate_audio_suffix = f" x{fmt_rate(rate)} mmr"
                audio_stem = fit_stem(folder, original_stem, rate_audio_suffix + ".mp3", max_stem=140,
                                      fallback_prefix="audio", fallback_seed=identity)
                preferred_audio = f"{audio_stem}{rate_audio_suffix}"
                # Readable names can collide between pitch modes, source revisions,
                # or different source extensions. Verify each candidate before reuse.
                for number in range(100000):
                    suffix = "" if number == 0 else f" ({number + 1})"
                    new_audio = f"{preferred_audio}{suffix}.mp3"
                    dst_a = os.path.join(folder, new_audio)
                    manifest_path = dst_a + ".json"
                    manifest = audio_records.get(_audio_cache_key(dst_a), {})
                    reusable = _verified_audio_record(dst_a, manifest, identity)
                    if reusable or not (os.path.exists(dst_a) or os.path.exists(manifest_path)):
                        break
                else:
                    raise RuntimeError("Too many audio filename collisions")
                text, ver, _, _ = build_rate(
                    header, sections, rate, fmt, od_flag, new_audio, od_override, hp_override,
                    ln_mode=ln_mode, ln_density=ln_density, ln_gap=ln_gap,
                )
                if reusable:
                    log("        verified audio already exists, reused")
                else:
                    if not ffmpeg:
                        raise RuntimeError("FFmpeg not found. Install FFmpeg and add it to PATH, then restart Jatotrainer. No beatmap was written.")
                    # A cached record that failed verification has no prestarted job.
                    temporary, job = jobs.pop(rate, None) or start_encode(rate)
                    try:
                        job.result()
                        # Exclusive creation protects files created since the check.
                        with open(temporary, "rb") as src, open(dst_a, "xb") as dst:
                            shutil.copyfileobj(src, dst)
                        record = {"identity": identity, "sha256": _file_digest(dst_a)}
                        _save_audio_records({_audio_cache_key(dst_a): record})
                        audio_records[_audio_cache_key(dst_a)] = record
                    finally:
                        if os.path.exists(temporary):
                            os.unlink(temporary)
                    log(f"        audio -> {new_audio}")
            osu_suffix = f" [mmr-x{fmt_rate(rate)}].osu"
            raw_stem = f"{info['artist']} - {info['title']} ({info['creator']}) [{ver}]"
            filename = fit_stem(folder, raw_stem, osu_suffix, max_stem=160,
                                fallback_prefix="chart", fallback_seed=f"{raw_stem}:{rate}")
            fname = f"{filename}{osu_suffix}"
            published, created = _publish_unique(folder, fname, text)
            log(f"[{fmt_rate(rate)}x] {'wrote' if created else 'already exists'} {published}")
            output_path = os.path.join(folder, published)
            if not os.path.isfile(output_path) or not os.path.isfile(dst_a):
                raise RuntimeError("Output chart or audio is missing after conversion")
            if result is not None:
                result(dict(path=output_path, version=ver, rate=rate, created=created, audio=dst_a))
            yield rate
    finally:
        for _, job in jobs.values():
            job.cancel()
        if pool:
            pool.shutdown(wait=True)
        for temporary, _ in jobs.values():
            if os.path.exists(temporary):
                os.unlink(temporary)


# --------------------------------------------------------------------------- #
# GUI
# --------------------------------------------------------------------------- #
def gradient_heading(text):
    """Render the blue-to-violet hero accent at 2x for high-DPI displays."""
    font = None
    for path in (os.path.join(os.environ.get("WINDIR", "C:/Windows"), "Fonts", "segoeuib.ttf"),
                 "/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf"):
        try:
            font = ImageFont.truetype(path, 38)
            break
        except OSError:
            pass
    if font is None:
        return None
    bounds = font.getbbox(text)
    width, height = bounds[2] - bounds[0] + 4, bounds[3] - bounds[1] + 8
    mask = Image.new("L", (width, height), 0)
    ImageDraw.Draw(mask).text((2 - bounds[0], 4 - bounds[1]), text, font=font, fill=255)
    image = Image.new("RGBA", mask.size)
    draw = ImageDraw.Draw(image)
    for x in range(width):
        t = x / max(1, width - 1)
        color = tuple(round(a + (b - a) * t) for a, b in zip((95, 166, 255), (170, 126, 247)))
        draw.line((x, 0, x, height), fill=color + (255,))
    image.putalpha(mask)
    return ctk.CTkImage(light_image=image, dark_image=image, size=(width // 2, height // 2))


def asset_path(name):
    return os.path.join(getattr(sys, "_MEIPASS", os.path.dirname(os.path.abspath(__file__))), "assets", name)


def load_poppins():
    """Register bundled fonts without requiring a system-wide installation."""
    for filename in ("Poppins-Regular.ttf", "Poppins-Bold.ttf"):
        path = asset_path(filename)
        if sys.platform == "win32":
            import ctypes
            ctypes.windll.gdi32.AddFontResourceExW(path, 0x10, 0)
        else:
            ctk.FontManager.load_font(path)
    ctk.ThemeManager.theme["CTkFont"]["family"] = "Poppins"
    from ui_components import install_text_alignment
    install_text_alignment()


class App(ctk.CTk):
    def __init__(self):
        load_poppins()
        super().__init__()
        ctk.set_appearance_mode("dark")
        self.title(APP_NAME)
        self.option_add("*Font", "Poppins 10")
        self.logo_icon = ImageTk.PhotoImage(Image.open(asset_path("logo.png")))
        self.iconphoto(True, self.logo_icon)
        if sys.platform == "win32":
            self.after(250, lambda: self.iconbitmap(asset_path("jatotrainer.ico")))
        self.geometry("1240x900")
        self.minsize(1080, 780)
        self.configure(fg_color=BG_MAIN)

        self.cfg = load_json(CONFIG_PATH, {})
        self.songs_dir = normalize_songs_dir(self.cfg.get("songs_dir")) or find_songs_folder()
        self.ffmpeg = find_ffmpeg()
        self.maps, self.visible, self.selected = [], [], None
        self.q = queue.Queue()
        self.busy = False

        self._build_ui()
        first_run = not self.cfg.get("setup_complete", bool(self.cfg))
        if first_run:
            self.cfg["setup_complete"] = False
            self.after_idle(self.show_initial_setup)
        elif not self.ffmpeg:
            self.after_idle(self.show_ffmpeg_setup)
        self._poll_job = self.after(100, self._poll)
        if self.songs_dir:
            self.start_scan()
        else:
            msg = "Couldn't find your osu! Songs folder - click Browse… and pick it (the folder that contains your map folders)."
            if lazer_detected():
                msg += "\nNote: osu!lazer stores maps differently and isn't supported; this tool needs osu!stable."
            self.status.configure(text=msg)
        self.update_follow_worker()
        if getattr(sys, "frozen", False) and not self.cfg.get("disable_update_check"):
            threading.Thread(target=self._check_update_worker, daemon=True).start()

    def _check_update_worker(self):
        try:
            found = updater.check_for_update(APP_VERSION)
        except Exception:
            return  # offline or rate-limited: just try again next launch
        if found:
            self.q.put(("call", lambda: self.show_update(found)))

    def show_update(self, update):
        self.available_update = update
        self.update_btn.configure(text=f"Update to v{update['version']}", state="normal")
        self.update_btn.pack(side="left")

    def start_update(self):
        from tkinter import messagebox
        update = self.available_update
        if not update or self.update_btn.cget("state") == "disabled":
            return
        if not updater.is_installed():
            # Portable or source copy: nothing to install over, so open the download page.
            webbrowser.open(update["page"])
            return
        size = f" ({update['size'] / 1e6:.0f} MB)" if update.get("size") else ""
        if self.busy:
            messagebox.showinfo(APP_NAME, "Wait for the current job to finish, then update.", parent=self)
            return
        if not messagebox.askyesno(APP_NAME, f"Download and install jatotrainer v{update['version']}{size}?\n\n"
                                   "jatotrainer will close, update and reopen by itself.", parent=self):
            return
        self.update_btn.configure(state="disabled", text="Downloading…")

        def progress(fraction):
            self.q.put(("call", lambda: self.update_btn.configure(text=f"Downloading {fraction:.0%}")))

        def work():
            try:
                path = updater.download_update(update, progress)
            except Exception as e:
                self.q.put(("call", lambda e=e: self._update_failed(e)))  # `e` is cleared after except
                return
            self.q.put(("call", lambda: self._install_update(path)))
        threading.Thread(target=work, daemon=True).start()

    def _update_failed(self, error):
        from tkinter import messagebox
        self.update_btn.configure(state="normal", text=f"Update to v{self.available_update['version']}")
        if messagebox.askyesno(APP_NAME, f"Update failed: {error}\n\nOpen the download page instead?", parent=self):
            webbrowser.open(self.available_update["page"])

    def _install_update(self, path):
        try:
            updater.run_installer(path)
        except OSError as e:
            self._update_failed(e)
            return
        self.destroy()

    def show_initial_setup(self):
        dialog = self._setup_dialog = ctk.CTkToplevel(self)
        dialog.title("Welcome to Jatotrainer")
        dialog.transient(self)
        dialog.resizable(False, False)
        ctk.CTkLabel(dialog,text="Welcome to Jatotrainer",font=ctk.CTkFont(size=24,weight="bold")).pack(padx=26,pady=(20,8))
        ctk.CTkLabel(dialog,text="Choose your osu!stable Songs folder to index your charts. Follow osu! selects the active chart for you.",
                     wraplength=420,justify="left").pack(padx=26,pady=(0,8))
        self._setup_status=ctk.CTkLabel(dialog,text=self.status.cget("text"),wraplength=420)
        self._setup_status.pack(padx=26,pady=8)
        self._setup_progress=ctk.CTkProgressBar(dialog,width=410)
        self._setup_progress.pack(padx=26,pady=8)
        self._setup_progress.set(1 if self.songs_dir and not self.busy and self.maps else 0)
        ctk.CTkSwitch(dialog,text="Follow osu!",variable=self.follow_var,command=self.toggle_follow).pack(anchor="w",padx=26,pady=8)
        controls=ctk.CTkFrame(dialog,fg_color="transparent")
        controls.pack(padx=26,pady=(8,20))

        def choose():
            path=filedialog.askdirectory(parent=dialog,title="Choose your osu!stable Songs folder")
            if path and not self.busy:
                self.songs_dir=normalize_songs_dir(path)
                self.cfg["songs_dir"]=self.songs_dir
                self.start_scan()

        def done():
            self.cfg.update(setup_complete=True,songs_dir=self.songs_dir,follow_osu=self.follow_var.get())
            save_json(CONFIG_PATH,self.cfg)
            dialog.destroy()
            if not self.ffmpeg:self.show_ffmpeg_setup()

        self._setup_browse=ctk.CTkButton(controls,text="Choose Songs folder…",command=choose)
        self._setup_browse.pack(side="left",padx=5)
        ctk.CTkButton(controls,text="Continue",width=100,command=done).pack(side="left",padx=5)
        self._setup_browse.configure(state="disabled" if self.busy else "normal")
        dialog.protocol("WM_DELETE_WINDOW",done)

    def setup_progress(self,text,value=None,done=False):
        dialog=getattr(self,"_setup_dialog",None)
        if dialog and dialog.winfo_exists():
            self._setup_status.configure(text=text)
            if value is not None:self._setup_progress.set(value)
            self._setup_browse.configure(state="normal" if done else "disabled")

    def show_ffmpeg_setup(self):
        if getattr(self, "_ffmpeg_dialog", None) and self._ffmpeg_dialog.winfo_exists():
            self._ffmpeg_dialog.lift()
            return
        self.ffmpeg = self.ffmpeg or find_ffmpeg()
        if self.ffmpeg:
            self.ffmpeg_setup_btn.grid_remove()
            return
        dialog = self._ffmpeg_dialog = ctk.CTkToplevel(self)
        dialog.title("FFmpeg setup")
        dialog.configure(fg_color=BG_PANEL)
        dialog.transient(self)
        dialog.resizable(False, False)
        dialog.geometry(f"+{self.winfo_rootx()+max(20,(self.winfo_width()-480)//2)}"
                        f"+{self.winfo_rooty()+max(20,(self.winfo_height()-315)//2)}")
        ctk.CTkLabel(dialog, text="FFmpeg not found", font=ctk.CTkFont(size=26, weight="bold")).pack(padx=28, pady=(24, 8))
        ctk.CTkLabel(dialog, text="Jatotrainer needs FFmpeg to change audio speed and compress audio. Download a standalone build and select its ZIP or executable.",
                     wraplength=425, justify="center").pack(padx=28)
        ctk.CTkButton(dialog, text="Download FFmpeg ↗", text_color="#8eb6ff",
                      font=ctk.CTkFont(size=14, underline=True), fg_color="transparent",
                      hover_color="#202b40", command=lambda: webbrowser.open(DOWNLOAD_URL)).pack(pady=12)
        status = ctk.CTkLabel(dialog, text="", text_color="#ff8888", wraplength=425)
        status.pack(padx=20)
        controls = ctk.CTkFrame(dialog, fg_color="transparent")
        controls.pack(padx=24, pady=(4, 20))
        installing = False

        def close():
            if not installing:
                dialog.destroy()

        def browse():
            nonlocal installing
            downloads = os.path.join(os.path.expanduser("~"), "Downloads")
            selection = filedialog.askopenfilename(parent=dialog, title="Select your downloaded FFmpeg",
                                                  initialdir=downloads if os.path.isdir(downloads) else os.path.expanduser("~"),
                                                  filetypes=[("FFmpeg or ZIP", (EXE_NAME, "*.zip")), ("All files", "*")])
            if not selection:
                return
            installing = True
            status.configure(text="Installing and checking FFmpeg…", text_color="#8eb6ff")
            choose.configure(state="disabled")
            later.configure(state="disabled")
            result = queue.Queue()

            def worker():
                try:
                    result.put((install_ffmpeg(selection), None))
                except Exception as error:
                    result.put((None, str(error)))

            def finish():
                nonlocal installing
                try:
                    path, error = result.get_nowait()
                except queue.Empty:
                    dialog.after(75, finish)
                    return
                installing = False
                if error is not None:
                    status.configure(text=error, text_color="#ff8888")
                    choose.configure(state="normal")
                    later.configure(state="normal")
                    return
                self.ffmpeg = path
                self.ffmpeg_setup_btn.grid_remove()
                close()
                self.status.configure(text="FFmpeg is ready. You can now process audio.")

            threading.Thread(target=worker, daemon=True).start()
            dialog.after(75, finish)

        later = ctk.CTkButton(controls, text="Not now", width=110, fg_color="#293147", command=close)
        later.pack(side="left", padx=6)
        choose = ctk.CTkButton(controls, text="Browse for FFmpeg…", width=175, command=browse)
        choose.pack(side="left", padx=6)
        dialog.protocol("WM_DELETE_WINDOW", close)
        dialog.bind("<Escape>", lambda _: close())
        dialog.wait_visibility()
        dialog.grab_set()
        choose.focus_set()

    # ---- layout ---- #
    def _build_ui(self):
        self.sidebar_expanded = self.cfg.get("sidebar_expanded", True)
        self.logs_expanded = self.cfg.get("logs_expanded", False)
        self._progress_job = None
        self.grid_columnconfigure(0, weight=0, minsize=500)
        self.grid_columnconfigure(1, weight=1, minsize=440)
        self.grid_rowconfigure(1, weight=1)

        header = ctk.CTkFrame(self, fg_color="#0c101b", border_width=1,
                               border_color="#23283a", corner_radius=28)
        self.header = header
        header.grid(row=0, column=0, columnspan=2, sticky="ew", padx=16, pady=(14, 6))
        header.grid_columnconfigure(0, weight=1)
        header.grid_rowconfigure(0, minsize=58)
        brand = ctk.CTkFrame(header, fg_color="transparent")
        brand.grid(row=0, column=0, sticky="w", padx=16, pady=(10, 6))
        logo = Image.open(asset_path("logo.png"))
        self.brand_logo = ctk.CTkImage(light_image=logo, dark_image=logo, size=(40, 46))
        ctk.CTkLabel(brand, text="", image=self.brand_logo, width=40, height=46).pack(side="left", padx=(0, 10))
        ctk.CTkLabel(brand, text="jatotrainer", font=ctk.CTkFont(family="Poppins", size=19, weight="bold")).pack(side="left")
        ctk.CTkLabel(brand, text=f"v{APP_VERSION}", width=56, height=24, fg_color="#15243e",
                     corner_radius=12, text_color="#8eb6ff", font=ctk.CTkFont(family="Poppins", size=11)).pack(side="left", padx=10)
        self.update_btn = ctk.CTkButton(brand, text="", height=26, corner_radius=13, fg_color="#2f7d4a",
                                        hover_color="#3b9a5c", font=ctk.CTkFont(family="Poppins", size=11, weight="bold"),
                                        command=self.start_update)  # packed only when an update exists
        self.available_update = None

        self.rates_controls = ctk.CTkFrame(header, fg_color="transparent")
        self.rates_controls.grid(row=0, column=1, sticky="e", padx=(8, 14), pady=(10, 6))
        self.sidebar_btn = ctk.CTkButton(self.rates_controls, text="Collapse sidebar", height=34,
                                         fg_color="#131a2a", hover_color="#202b40", corner_radius=17,
                                         border_width=1, border_color="#293147",
                                         command=self.toggle_sidebar)
        self.sidebar_btn.pack(side="left", padx=(0, 8))
        self.detect_btn = ctk.CTkButton(self.rates_controls, text="Detect from osu!", height=34,
                                        fg_color="#131a2a", hover_color="#202b40", corner_radius=17,
                                        border_width=1, border_color="#293147",
                                        command=self.detect_current)
        self.detect_btn.pack(side="left", padx=(0, 12))
        self.follow_var = tk.BooleanVar(value=self.cfg.get("follow_osu", True))
        ctk.CTkSwitch(self.rates_controls, text="Follow osu!", variable=self.follow_var,
                      progress_color=ACCENT, command=self.toggle_follow).pack(side="left", padx=(0, 12))
        self.compact_btn = ctk.CTkButton(self.rates_controls, text="Compact", width=86, height=34,
                                         fg_color="#131a2a", hover_color="#202b40",
                                         corner_radius=17, command=self.enter_compact)
        self.compact_btn.pack(side="left")

        self.tab_bar = ctk.CTkFrame(header, fg_color="#131a2a", corner_radius=18,
                                    border_width=1, border_color="#23283a")
        self.tab_bar.grid(row=1, column=0, columnspan=2, sticky="w", padx=16, pady=(0, 10))
        self.rates_tab_btn = ctk.CTkButton(self.tab_bar, text="Rates", width=76, height=30,
                                           corner_radius=15, command=lambda: self.switch_tab("rates"))
        self.rates_tab_btn.pack(side="left", padx=(3, 2), pady=3)
        self.pack_btn = ctk.CTkButton(self.tab_bar, text="Pack", width=76, height=30,
                                      corner_radius=15, command=lambda: self.switch_tab("pack"))
        self.pack_btn.pack(side="left", padx=2, pady=3)
        self.marathon_btn = ctk.CTkButton(self.tab_bar, text="Marathon", width=98, height=30,
                                          corner_radius=15, command=lambda: self.switch_tab("marathon"))
        self.marathon_btn.pack(side="left", padx=2, pady=3)
        self.conversion_btn = ctk.CTkButton(self.tab_bar, text="StepMania", width=104, height=30,
                                            corner_radius=15, command=lambda: self.switch_tab("conversion"))
        self.conversion_btn.pack(side="left", padx=(2, 3), pady=3)
        self._tab_buttons = {
            "rates": self.rates_tab_btn,
            "pack": self.pack_btn,
            "marathon": self.marathon_btn,
            "conversion": self.conversion_btn,
        }
        self.active_tab = "rates"

        self.ffmpeg_setup_btn = ctk.CTkButton(header, text="Set up FFmpeg", width=145, height=30,
                                              corner_radius=15, command=self.show_ffmpeg_setup)
        if not self.ffmpeg:
            self.ffmpeg_setup_btn.grid(row=1, column=1, sticky="e", padx=16, pady=(0, 10))

        # left: library
        left = ctk.CTkFrame(self, fg_color=BG_PANEL, corner_radius=22, border_width=1, border_color="#22283a")
        self.sidebar = left
        left.grid(row=1, column=0, sticky="nsew", padx=(16, 8), pady=16)
        left.grid_columnconfigure(0, weight=1)
        left.grid_rowconfigure(3, weight=1)

        top = ctk.CTkFrame(left, fg_color="transparent")
        top.grid(row=0, column=0, sticky="ew", padx=14, pady=(14, 6))
        top.grid_columnconfigure(0, weight=1)
        ctk.CTkLabel(top, text="Chart library", font=ctk.CTkFont(family="Poppins", size=18, weight="bold")).grid(row=0, column=0, sticky="w")
        self.browse_btn = ctk.CTkButton(top, text="Browse…", width=80, fg_color="#171c2c", hover_color="#242d45", command=self.browse)
        self.browse_btn.grid(row=0, column=1, padx=(0, 6))
        ctk.CTkButton(top, text="Rescan", width=70, fg_color="#171c2c", hover_color="#242d45",
                      command=self.start_scan).grid(row=0, column=2)

        filt = ctk.CTkFrame(left, fg_color="transparent")
        filt.grid(row=1, column=0, sticky="ew", padx=14, pady=4)
        filt.grid_columnconfigure(0, weight=1)
        self.search_entry = ctk.CTkEntry(filt, placeholder_text="Search artist, title, mapper, diff…", height=34)
        self.search_entry.grid(row=0, column=0, sticky="ew")
        self.search_entry.bind("<KeyRelease>", lambda e: self.refresh_list())
        self.keys_var = tk.StringVar(value="All keys")
        ctk.CTkOptionMenu(filt, values=["All keys"] + [f"{k}K" for k in range(1, 11)], variable=self.keys_var,
                          width=100, fg_color="#171c2c", button_color="#242d45",
                          command=lambda _: self.refresh_list()).grid(row=0, column=1, padx=(8, 0))
        cnt = ctk.CTkFrame(left, fg_color="transparent")
        cnt.grid(row=2, column=0, sticky="ew", padx=16)
        cnt.grid_columnconfigure(0, weight=1)
        self.count_lbl = ctk.CTkLabel(cnt, text="", text_color="#8888a0", anchor="w")
        self.count_lbl.grid(row=0, column=0, sticky="ew")
        style = ttk.Style()
        style.theme_use("clam")
        style.layout("Maps.Treeview", [("Treeview.treearea", {"sticky": "nswe"})])
        style.configure("Maps.Treeview", background=BG_PANEL, fieldbackground=BG_PANEL, foreground="#e6e6f0",
                        rowheight=30, borderwidth=0, font=("Poppins", 10))
        style.configure("Maps.Treeview.Heading", background="#171c2c", foreground="#c0c0d0", relief="flat",
                        font=("Poppins", 9, "bold"))
        style.map("Maps.Treeview", background=[("selected", ACCENT)], foreground=[("selected", "#ffffff")])
        style.map("Maps.Treeview.Heading", background=[("active", "#242d45")])

        tf = ctk.CTkFrame(left, fg_color="transparent")
        tf.grid(row=3, column=0, sticky="nsew", padx=10, pady=(4, 12))
        tf.grid_columnconfigure(0, weight=1)
        tf.grid_rowconfigure(0, weight=1)
        self.tree = ttk.Treeview(tf, columns=("song", "diff", "mapper", "keys", "bpm"), show="headings",
                                 style="Maps.Treeview", selectmode="browse",
                                 )
        self.tree.configure(takefocus=False)
        for col, text, w in (("song", "Artist - Title", 190), ("diff", "Difficulty", 105), ("mapper", "Mapper", 80),
                             ("keys", "Keys", 40), ("bpm", "BPM", 45)):
            self.tree.heading(col, text=text)
            self.tree.column(col, width=w, anchor="w" if col in ("song", "diff", "mapper") else "center")
        sb = ctk.CTkScrollbar(tf, command=self.tree.yview)
        self.tree.configure(yscrollcommand=sb.set)
        self.tree.grid(row=0, column=0, sticky="nsew")
        sb.grid(row=0, column=1, sticky="ns")
        self.tree.bind("<<TreeviewSelect>>", self.on_select)

        # right: controls
        right_shell = ctk.CTkFrame(self, fg_color=BG_PANEL, corner_radius=22,
                                   border_width=1, border_color="#22283a")
        self.right_shell = right_shell
        right_shell.grid(row=1, column=1, sticky="nsew", padx=(8, 16), pady=16)
        right_shell.grid_columnconfigure(0, weight=1)
        right_shell.grid_rowconfigure(0, weight=1)
        self.conversion_dock = ctk.CTkFrame(right_shell, fg_color=BG_PANEL, corner_radius=18)
        self.conversion_dock.grid(row=1, column=0, sticky="ew", padx=8, pady=(0, 8))
        self.conversion_dock.grid_columnconfigure(0, weight=1)
        right = ctk.CTkScrollableFrame(right_shell, fg_color=BG_PANEL, corner_radius=22,
                                       border_width=1, border_color="#22283a",
                                       scrollbar_button_color="#27304a",
                                       scrollbar_button_hover_color="#3d4c72")
        self.workspace = right
        right.grid(row=0, column=0, sticky="nsew", padx=6, pady=(6, 0))
        right.grid_columnconfigure(0, weight=1)
        right.grid_rowconfigure(8, weight=1)

        from ui_components import TextCanvas
        self.chart_canvas = TextCanvas(right, height=260, bg=BG_PANEL, highlightthickness=0)
        self.chart_canvas.grid(row=0, column=0, sticky="ew", padx=18, pady=(18, 4))
        self.background_image = None
        self.chart_canvas.bind("<Configure>", lambda _: self._draw_chart_card())
        self.card_sub = ctk.CTkLabel(right,
                                     text="Select a chart in the sidebar, or detect your current osu! selection.",
                                     anchor="w", text_color="#8992a6", wraplength=520, justify="left",
                                     font=ctk.CTkFont(family="Poppins", size=12))
        self.card_sub.grid(row=1, column=0, sticky="ew", padx=22, pady=(2, 12))

        rhead = ctk.CTkFrame(right, fg_color="transparent")
        rhead.grid(row=2, column=0, sticky="ew", padx=18)
        rhead.grid_columnconfigure(0, weight=1)
        ctk.CTkLabel(rhead, text="RATES", anchor="w", text_color="#8888a0",
                     font=ctk.CTkFont(family="Poppins", size=11, weight="bold")).grid(row=0, column=0, sticky="w")
        ctk.CTkButton(rhead, text="Clear", width=50, height=22, fg_color="transparent", hover_color="#2a2a36",
                      text_color="#8888a0", command=lambda: self.rates_var.set("")).grid(row=0, column=2)
        ctk.CTkButton(rhead, text="Select all", width=70, height=22, fg_color="transparent", hover_color="#2a2a36",
                      text_color="#8888a0",
                      command=lambda: self.rates_var.set(", ".join(QUICK_RATES))).grid(row=0, column=1)
        chips = ctk.CTkFrame(right, fg_color="transparent")
        chips.grid(row=3, column=0, sticky="ew", padx=14, pady=(2, 0))
        self.chip_btns = {}
        for i, r in enumerate(QUICK_RATES):
            b = ctk.CTkButton(chips, text=f"{r}x", width=56, height=28, fg_color="#171c2c",
                              hover_color="#242d45", command=lambda r=r: self.toggle_rate(r))
            b.grid(row=i // 8, column=i % 8, padx=3, pady=3)
            self.chip_btns[r] = b
        self.rates_var = tk.StringVar(value=self.cfg.get("rates", "1.1, 1.2, 1.3"))
        self.rates_var.trace_add("write", lambda *_: self.on_options_changed())
        rate_box = ctk.CTkFrame(right, fg_color="transparent")
        rate_box.grid(row=4, column=0, sticky="ew", padx=18, pady=(4, 10))
        rate_box.grid_columnconfigure(1, weight=1)
        # Slider for in-between rates like 1.65 or 1.75; typing still accepts 0.1-5.
        self.rate_slider_value = 1.25
        self.rate_slider = ctk.CTkSlider(rate_box, from_=0.5, to=2, number_of_steps=150, progress_color=ACCENT,
                                         command=self._on_rate_slider)
        self.rate_slider.set(self.rate_slider_value)
        self.rate_slider.grid(row=0, column=0, columnspan=2, sticky="ew", pady=(2, 0))
        self.rate_slider_label = ctk.CTkLabel(rate_box, text="", width=130, anchor="e",
                                              font=ctk.CTkFont(family="Poppins", size=13, weight="bold"))
        self.rate_slider_label.grid(row=0, column=2, padx=(8, 6))
        ctk.CTkButton(rate_box, text="+ Add", width=60, height=28, fg_color="#171c2c", hover_color="#242d45",
                      command=self.add_slider_rate).grid(row=0, column=3)
        ctk.CTkEntry(rate_box, textvariable=self.rates_var, height=34,
                     placeholder_text="e.g. 1.1, 1.25, 1.35").grid(row=1, column=0, columnspan=4, sticky="ew", pady=(6, 0))
        self.rates_warning = ctk.CTkLabel(rate_box, text="", text_color="#f5a524", anchor="w", justify="left",
                                          font=ctk.CTkFont(family="Poppins", size=11))
        self.rates_warning.grid(row=2, column=0, columnspan=4, sticky="w")

        ctk.CTkLabel(right, text="DIFFICULTY NAME FORMAT", anchor="w", text_color="#8888a0",
                     font=ctk.CTkFont(family="Poppins", size=11, weight="bold")).grid(row=5, column=0, sticky="ew", padx=18)
        fmtrow = ctk.CTkFrame(right, fg_color="transparent")
        fmtrow.grid(row=6, column=0, sticky="ew", padx=18, pady=(2, 0))
        fmtrow.grid_columnconfigure(0, weight=1)
        self.fmt_var = tk.StringVar(value=self.cfg.get("format", DEFAULT_FORMAT))
        self.fmt_var.trace_add("write", lambda *_: self.on_options_changed())
        ctk.CTkEntry(fmtrow, textvariable=self.fmt_var, height=34).grid(row=0, column=0, sticky="ew")
        ctk.CTkOptionMenu(fmtrow, values=FORMAT_PRESETS, width=100, fg_color="#171c2c", button_color="#242d45",
                          dynamic_resizing=False, variable=tk.StringVar(value="Presets"), command=self.fmt_var.set).grid(row=0, column=1, padx=(8, 0))
        self.preview = ctk.CTkLabel(right, text="", anchor="w", wraplength=520, justify="left",
                                    text_color=ACCENT)
        self.preview.grid(row=7, column=0, sticky="ew", padx=18, pady=(6, 0))

        opts = ctk.CTkFrame(right, fg_color="transparent")
        opts.grid(row=9, column=0, sticky="ew", padx=18, pady=(10, 0))
        ctk.CTkLabel(opts, text="Placeholders: {diff} {rate} {bpm} {bpm_orig} {od} {pct} {ln}",
                     text_color="#6a6a80", font=ctk.CTkFont(family="Poppins", size=11)).pack(anchor="w", pady=(0, 6))
        self.pitch_var = tk.BooleanVar(value=self.cfg.get("pitch", True))
        self.od_var = tk.BooleanVar(value=self.cfg.get("od", False))
        ctk.CTkSwitch(opts, text="Change pitch with speed (nightcore / DT style)", variable=self.pitch_var,
                      progress_color=ACCENT).pack(anchor="w", pady=2)
        ctk.CTkSwitch(opts, text="Scale OD like DT/HT would", variable=self.od_var,
                      progress_color=ACCENT).pack(anchor="w", pady=2)

        odrow = ctk.CTkFrame(opts, fg_color="transparent")
        odrow.pack(anchor="w", fill="x", pady=(8, 2))
        self.od_override_enabled = tk.BooleanVar(value=self.cfg.get("od_override_enabled", True))
        self.od_override_value = tk.StringVar(value=str(self.cfg.get("od_override", "8")))
        ctk.CTkSwitch(odrow, text="Set fixed OD (0–10)", variable=self.od_override_enabled,
                      progress_color=ACCENT).pack(side="left", padx=(0, 12))
        ctk.CTkEntry(odrow, textvariable=self.od_override_value, width=70).pack(side="left")
        ctk.CTkLabel(opts, text="Fixed OD overrides rate-based OD scaling.", text_color="#8992a6",
                     font=ctk.CTkFont(family="Poppins", size=11)).pack(anchor="w")
        self.od_override_enabled.trace_add("write", lambda *_: self.on_options_changed())
        self.od_override_value.trace_add("write", lambda *_: self.on_options_changed())
        self.od_var.trace_add("write", lambda *_: self.on_options_changed())

        brrow = ctk.CTkFrame(opts, fg_color="transparent")
        brrow.pack(anchor="w", fill="x", pady=(8, 2))
        saved = self.cfg.get("bitrate", DEFAULT_BITRATE)
        self.bitrate_var = tk.StringVar(value=f"{saved if saved in BITRATES else DEFAULT_BITRATE} kbps")
        ctk.CTkLabel(brrow, text="Audio bitrate").pack(side="left", padx=(0, 12))
        ctk.CTkOptionMenu(brrow, values=[f"{b} kbps" for b in BITRATES], variable=self.bitrate_var, width=110,
                          fg_color="#171c2c", button_color="#242d45").pack(side="left")
        self.bitrate_warning = ctk.CTkLabel(opts, text="", text_color="#f5a524", anchor="w", justify="left",
                                            wraplength=520, font=ctk.CTkFont(family="Poppins", size=11))
        self.bitrate_warning.pack(anchor="w")
        self.bitrate_var.trace_add("write", lambda *_: self._update_bitrate_warning())
        self._update_bitrate_warning()

        saved_ln_mode = self.cfg.get("ln_mode", ln_transform.DEFAULT_MODE)
        if saved_ln_mode not in ln_transform.LN_MODE_LABELS:
            saved_ln_mode = ln_transform.DEFAULT_MODE
        saved_ln_density = self.cfg.get("ln_density", ln_transform.DEFAULT_DENSITY)
        if saved_ln_density not in ln_transform.LN_DENSITY_LABELS:
            saved_ln_density = ln_transform.DEFAULT_DENSITY
        saved_ln_gap = self.cfg.get("ln_gap", ln_transform.DEFAULT_GAP)
        if saved_ln_gap not in ln_transform.LN_GAP_LABELS:
            saved_ln_gap = ln_transform.DEFAULT_GAP

        self.ln_mode_var = tk.StringVar(value=ln_transform.LN_MODE_LABELS[saved_ln_mode])
        self.ln_density_var = tk.StringVar(value=ln_transform.LN_DENSITY_LABELS[saved_ln_density])
        self.ln_gap_var = tk.StringVar(value=ln_transform.LN_GAP_LABELS[saved_ln_gap])

        self.ln_row = ctk.CTkFrame(opts, fg_color="transparent")
        self.ln_row.pack(anchor="w", fill="x", pady=(8, 2))
        ctk.CTkLabel(self.ln_row, text="Long notes").pack(side="left", padx=(0, 12))
        self.ln_mode_seg = ctk.CTkSegmentedButton(
            self.ln_row,
            values=[ln_transform.LN_MODE_LABELS[k] for k in ln_transform.LN_MODES],
            variable=self.ln_mode_var,
            selected_color=ACCENT,
            selected_hover_color=ACCENT_HOVER,
            fg_color="#171c2c",
            unselected_color="#171c2c",
            unselected_hover_color="#242d45",
        )
        self.ln_mode_seg.pack(side="left")

        self.ln_detail_row = ctk.CTkFrame(opts, fg_color="transparent")
        self.ln_param_label = ctk.CTkLabel(self.ln_detail_row, text="Note density")
        self.ln_param_label.pack(side="left", padx=(0, 12))
        self.ln_density_menu = ctk.CTkOptionMenu(
            self.ln_detail_row,
            values=[ln_transform.LN_DENSITY_LABELS[k] for k in ln_transform.LN_DENSITIES],
            variable=self.ln_density_var,
            width=130,
            fg_color="#171c2c",
            button_color="#242d45",
        )
        self.ln_gap_menu = ctk.CTkOptionMenu(
            self.ln_detail_row,
            values=[ln_transform.LN_GAP_LABELS[k] for k in ln_transform.LN_GAPS],
            variable=self.ln_gap_var,
            width=130,
            fg_color="#171c2c",
            button_color="#242d45",
        )
        self.use_1x_btn = ctk.CTkButton(
            self.ln_detail_row,
            text="1× speed",
            width=80,
            height=28,
            fg_color="#171c2c",
            hover_color="#242d45",
            command=self.toggle_original_rate,
        )
        self.ln_hint = ctk.CTkLabel(
            opts,
            text="",
            text_color="#8992a6",
            anchor="w",
            justify="left",
            wraplength=520,
            font=ctk.CTkFont(family="Poppins", size=11),
        )
        for var in (self.ln_mode_var, self.ln_density_var, self.ln_gap_var):
            var.trace_add("write", lambda *_: self.on_options_changed())

        self.gen_btn = ctk.CTkButton(self.conversion_dock, text="Create rates", height=44, corner_radius=22, border_width=1, border_color="#78a8ff", fg_color=ACCENT,
                                     hover_color=ACCENT_HOVER, font=ctk.CTkFont(family="Poppins", size=15, weight="bold"),
                                     command=self.on_generate, state="disabled")
        self.gen_btn.grid(row=0, column=0, sticky="ew", padx=18, pady=(12, 6))
        progress_card = ctk.CTkFrame(self.conversion_dock, fg_color=BG_MAIN, corner_radius=16,
                                     border_width=1, border_color="#222c42")
        progress_card.grid(row=1, column=0, sticky="ew", padx=18, pady=(6, 4))
        progress_card.grid_columnconfigure(0, weight=1)
        self.progress_label = ctk.CTkLabel(progress_card, text="Ready to convert", anchor="w",
                                           text_color="#94a3b8", font=ctk.CTkFont(family="Poppins", size=12))
        self.progress_label.grid(row=0, column=0, sticky="ew", padx=14, pady=(8, 0))
        self.progress = ctk.CTkProgressBar(progress_card, progress_color=ACCENT,
                                           fg_color="#24304a", height=10, corner_radius=5)
        self.progress.set(0)
        self.progress.grid(row=1, column=0, sticky="ew", padx=14, pady=(4, 14))

        self.last_output_folder = None
        self.result_card = ctk.CTkFrame(self.conversion_dock, fg_color="#0d1f1a", corner_radius=14,
                                        border_width=1, border_color="#1f5e45")
        self.result_card.grid_columnconfigure(0, weight=1)
        result_text = ctk.CTkFrame(self.result_card, fg_color="transparent")
        result_text.grid(row=0, column=0, sticky="ew", padx=(12, 8), pady=8)
        self.result_title = ctk.CTkLabel(result_text, text="", anchor="w", text_color="#ecfdf5",
                                         font=ctk.CTkFont(family="Poppins", size=12, weight="bold"))
        self.result_title.pack(anchor="w")
        self.result_sub = ctk.CTkLabel(result_text, text="", anchor="w", text_color="#94a3b8",
                                       font=ctk.CTkFont(family="Poppins", size=11))
        self.result_sub.pack(anchor="w")
        self.open_folder_btn = ctk.CTkButton(self.result_card, text="Open folder ↗", width=116, height=30,
                                             corner_radius=14, fg_color="#1b4332", hover_color="#255c45",
                                             command=self.open_last_output_folder)
        self.open_folder_btn.grid(row=0, column=1, padx=(0, 4), pady=8)
        self.result_close_btn = ctk.CTkButton(self.result_card, text="×", width=28, height=28,
                                              corner_radius=14, fg_color="transparent", hover_color="#1b3a2e",
                                              text_color="#94a3b8", command=self._hide_result_card)
        self.result_close_btn.grid(row=0, column=2, padx=(0, 8), pady=8)

        self.logs_panel = ctk.CTkFrame(right, fg_color="transparent")
        self.logs_panel.grid(row=12, column=0, sticky="ew", padx=18, pady=(4, 2))
        self.logs_panel.grid_columnconfigure(0, weight=1)
        self.logs_btn = ctk.CTkButton(self.logs_panel, text="Expand conversion logs  ▾",
                                      anchor="w", height=30, fg_color="transparent",
                                      hover_color="#24304a", text_color="#94a3b8",
                                      command=self.toggle_logs)
        self.logs_btn.grid(row=0, column=0, sticky="ew")
        self.log = ctk.CTkTextbox(self.logs_panel, height=100, fg_color=BG_MAIN,
                                  text_color="#cbd5e1", corner_radius=10,
                                  font=ctk.CTkFont(family="Poppins", size=11))
        self.log.grid(row=1, column=0, sticky="ew", pady=(6, 4))
        self.log.configure(state="disabled")
        self.status = ctk.CTkLabel(right, text="", anchor="w", text_color="#94a3b8",
                                    wraplength=520, justify="left", font=ctk.CTkFont(family="Poppins", size=12))
        self.status.grid(row=13, column=0, sticky="ew", padx=18, pady=(2, 14))
        self._apply_sidebar()
        self._apply_logs()
        self._set_active_tab("rates")

        self.on_options_changed()

    def enter_compact(self):
        if getattr(self, "compact_active", False):
            return
        from compact_mode import CompactMode
        popover = getattr(self, "_active_popover", None)
        if popover is not None and popover.winfo_exists():
            popover.destroy()
        self._full_geometry = self.geometry()
        self._full_state = self.state()
        self.state("normal")
        self._full_follow = self.follow_var.get()
        self._compact_widgets = [w for w in self.winfo_children() if w.winfo_manager() == "grid"]
        for widget in self._compact_widgets:
            widget.grid_remove()
        self.compact_active = True
        self.grid_columnconfigure(0, weight=1, minsize=0)
        self.grid_columnconfigure(1, weight=0, minsize=0)
        self.grid_rowconfigure(0, weight=1)
        self.grid_rowconfigure(1, weight=0)
        self.minsize(300, 500)
        self.geometry("300x500")
        self.od_override_enabled.set(True)
        self.compact = CompactMode(self)
        self.compact.grid(row=0, column=0, columnspan=2, rowspan=2, sticky="nsew")
        if not self.follow_var.get():
            self.follow_var.set(True)
            self.update_follow_worker()
        self.compact.refresh()

    def exit_compact(self):
        if not getattr(self, "compact_active", False):
            return
        self.compact_active = False
        popover = getattr(self, "_active_popover", None)
        if popover is not None and popover.winfo_exists():
            popover.destroy()
        self.compact.destroy()
        self.grid_rowconfigure(0, weight=0)
        self.grid_rowconfigure(1, weight=1)
        self.grid_columnconfigure(1, weight=1, minsize=440)
        self.minsize(1080, 780)
        self.geometry(self._full_geometry)
        self.state(self._full_state)
        for widget in self._compact_widgets:
            widget.grid()
        self._apply_sidebar()
        self._set_active_tab("rates")
        self.follow_var.set(self._full_follow)
        self.update_follow_worker()
        self.on_options_changed()

    def _set_active_tab(self, tab):
        self.active_tab = tab
        for name, btn in getattr(self, "_tab_buttons", {}).items():
            active = name == tab
            btn.configure(
                fg_color=ACCENT if active else "transparent",
                hover_color=ACCENT_HOVER if active else "#202b40",
                text_color="#ffffff" if active else "#a8b2c5",
            )

    def switch_tab(self, tab):
        if tab == "rates":
            self.back_from_pack()
        elif tab == "pack":
            self.open_pack_maker()
        elif tab == "marathon":
            self.open_marathon_maker()
        elif tab == "conversion":
            self.open_conversion()

    def open_conversion(self):
        from conversion_ui import ConversionPage
        self._set_active_tab("conversion")
        if not hasattr(self, "conversion_page") or not self.conversion_page.winfo_exists():
            self.update_idletasks()
            self.conversion_page = ConversionPage(self, sys.modules[__name__])
        self.show_pack_page(self.conversion_page, tab="conversion")
        if self.conversion_page.follows_osu():
            self.conversion_page.follow_selection(getattr(self, "_latest_osu_selection", None), force=True)

    def back_from_conversion(self):
        self.back_from_pack()

    def open_pack_maker(self):
        existing = getattr(self, "pack_window", None)
        if existing is not None and existing.winfo_exists():
            from pack_maker import PackMaker
            if isinstance(existing, PackMaker):
                self.show_pack_page(existing, tab="pack")
            else:
                existing.lift()
            return
        from pack_maker import PackSetup
        self.pack_window = PackSetup(self)

    def open_marathon_maker(self):
        from marathon_maker import MarathonMaker, MarathonSetup
        existing = getattr(self, "marathon_window", None)
        if existing is not None and existing.winfo_exists():
            if isinstance(existing, MarathonMaker):
                self.show_pack_page(existing, tab="marathon")
            else:
                existing.lift()
            return
        self.marathon_window = MarathonSetup(self)

    def show_pack_page(self, page, tab=None):
        popover = getattr(self, "_active_popover", None)
        if popover is not None and popover.winfo_exists():
            popover.destroy()
        if tab is None:
            if page is getattr(self, "pack_window", None):
                tab = "pack"
            elif page is getattr(self, "marathon_window", None):
                tab = "marathon"
            elif page is getattr(self, "conversion_page", None):
                tab = "conversion"
        if tab:
            self._set_active_tab(tab)
        page.active = True
        page.grid(row=1, column=0, columnspan=2, sticky="nsew")
        page.tkraise()
        self.sidebar.grid_remove()
        self.right_shell.grid_remove()
        self.rates_controls.grid_remove()
        for name in ("pack_window", "marathon_window", "conversion_page"):
            other = getattr(self, name, None)
            if other is not None and other is not page and other.winfo_exists() and hasattr(other, "active"):
                other.active = False
                other.grid_remove()
        self.update_follow_worker()
        self.grid_columnconfigure(0, weight=1, minsize=0)
        self.grid_columnconfigure(1, weight=0, minsize=0)
        self.grid_rowconfigure(1, weight=1)

    def back_from_pack(self):
        popover = getattr(self, "_active_popover", None)
        if popover is not None and popover.winfo_exists():
            popover.destroy()
        self._set_active_tab("rates")
        self.grid_columnconfigure(1, weight=1, minsize=440)
        self.right_shell.grid()
        self.rates_controls.grid()
        self._apply_sidebar()
        for name in ("pack_window", "marathon_window", "conversion_page"):
            page = getattr(self, name, None)
            if page is not None and page.winfo_exists() and hasattr(page, "active"):
                page.active = False
                page.grid_remove()
        self.update_follow_worker()

    def _apply_sidebar(self):
        if self.sidebar_expanded:
            self.sidebar.grid()
            self.grid_columnconfigure(0, minsize=500, weight=0)
            self.sidebar_btn.configure(text="Collapse sidebar")
        else:
            self.sidebar.grid_remove()
            self.grid_columnconfigure(0, minsize=0, weight=0)
            self.sidebar_btn.configure(text="Expand sidebar")

    def toggle_sidebar(self):
        self.sidebar_expanded = not self.sidebar_expanded
        self._apply_sidebar()
        self.cfg["sidebar_expanded"] = self.sidebar_expanded
        save_json(CONFIG_PATH, self.cfg)

    def _apply_logs(self):
        if self.logs_expanded:
            self.log.grid()
            self.logs_btn.configure(text="Collapse conversion logs  ▴")
        else:
            self.log.grid_remove()
            self.logs_btn.configure(text="Expand conversion logs  ▾")

    def toggle_logs(self):
        self.logs_expanded = not self.logs_expanded
        self._apply_logs()
        self.cfg["logs_expanded"] = self.logs_expanded
        save_json(CONFIG_PATH, self.cfg)

    def _set_progress(self, value, finished=False, failed=False):
        if self._progress_job is not None:
            self.after_cancel(self._progress_job)
            self._progress_job = None
        color = "#34d399" if finished else "#fb7185" if failed else ACCENT
        self.progress.configure(progress_color=color)
        label = "Complete · 100%" if finished else "Creating rates failed" if failed else f"Creating rates · {value:.0%}"
        self.progress_label.configure(text=label, text_color=color)
        start = self.progress.get()
        if failed or value == 0:
            self.progress.set(value)
            return
        def frame(step=1):
            self.progress.set(start + (value - start) * step / 12)
            if step < 12:
                self._progress_job = self.after(16, lambda: frame(step + 1))
            else:
                self._progress_job = None
        frame()

    # ---- library ---- #
    def browse(self):
        from pack_maker import FolderPicker
        def chosen(d):
            self.songs_dir = normalize_songs_dir(d)
            self.cfg["songs_dir"] = self.songs_dir
            save_json(CONFIG_PATH, self.cfg)
            self.start_scan()
        FolderPicker(self, self.browse_btn, self.songs_dir, chosen)

    def start_scan(self, completion_message=None):
        if not self.songs_dir or self.busy:
            return
        self.busy = True
        self._scan_status = completion_message
        self._scan_selected_path = (self.selected or {}).get('path')
        self.status.configure(text=f"Scanning {self.songs_dir} …")
        self.count_lbl.configure(text="Scanning…")
        self.setup_progress(f"Scanning {self.songs_dir} …",0)
        self.on_options_changed()

        def work():
            try:
                maps, stats = scan_songs(self.songs_dir, lambda i, t: self.q.put(("scanprog", i, t)))
                self.q.put(("scandone", maps, stats))
            except Exception as e:
                self.q.put(("scanerr", str(e)))

        threading.Thread(target=work, daemon=True).start()

    def refresh_list(self):
        q = self.search_entry.get().lower().strip()
        k = self.keys_var.get()
        words = q.split()
        self.tree.delete(*self.tree.get_children())
        self.visible = []
        for m in self.maps:
            if m.get("gen"):
                continue
            if k != "All keys" and m["keys"] != int(k[:-1]):
                continue
            hay = f"{m['artist']} {m['title']} {m['creator']} {m['version']}".lower()
            if all(w in hay for w in words):
                self.visible.append(m)
        self.visible.sort(key=lambda m: (m["artist"].lower(), m["title"].lower(), m["keys"], m["version"].lower()))
        for i, m in enumerate(self.visible[:LIST_LIMIT]):
            self.tree.insert("", "end", iid=str(i), values=(f"{m['artist']} - {m['title']}", m["version"],
                                                           m["creator"], f"{m['keys']}K", m["bpm"]))
        extra = "" if len(self.visible) <= LIST_LIMIT else f" (showing first {LIST_LIMIT}, refine search)"
        self.count_lbl.configure(text=f"{len(self.visible)} difficulties{extra}")

    def on_select(self, _=None):
        sel = self.tree.selection()
        if not sel:
            return
        self.selected = self.visible[int(sel[0])]
        m = self.selected
        self.background_image = None
        try:
            import csv
            _, sections = parse_osu(m["path"])
            for line in sec(sections, "Events"):
                row = next(csv.reader([line]))
                if len(row) >= 3 and row[0].strip() in ("0", "Background"):
                    filename = row[2].replace("\\", os.sep)
                    candidate = os.path.realpath(os.path.join(os.path.dirname(m["path"]), filename))
                    base = os.path.realpath(os.path.dirname(m["path"]))
                    if os.path.commonpath([base, candidate]) == base:
                        with Image.open(candidate) as im:
                            self.background_image = im.convert("RGB")
                    break
        except (OSError, ValueError, StopIteration):
            pass
        self.card_sub.configure(text=f"{m['artist']} · {m['title']} · mapped by {m['creator']}")
        self.on_options_changed()

    def select_map(self, m):
        """Select a map in the list. If it's filtered out or beyond the display limit,
        narrow the list to it (search by title + difficulty) so it can be shown."""
        def shown():
            return m in self.visible and self.visible.index(m) < LIST_LIMIT

        if not shown():
            self.keys_var.set("All keys")
            self.search_entry.delete(0, "end")
            self.search_entry.insert(0, f"{m['title']} {m['version']}")
            self.refresh_list()
        if not shown():  # still too many matches: add the artist and mapper too
            self.search_entry.delete(0, "end")
            self.search_entry.insert(0, f"{m['artist']} {m['title']} {m['version']} {m['creator']}")
            self.refresh_list()
        if shown():
            i = str(self.visible.index(m))
            self.tree.selection_set(i)
            self.tree.see(i)
            return True
        return False

    def apply_selection(self, sel, verb):
        """Match + select; returns a status message explaining what happened."""
        m, n = match_selection(self.maps, sel, self.songs_dir)
        name = f"{sel['artist'] or '?'} - {sel['title'] or '?'} [{sel['version'] or '?'}]"
        if m and m.get("gen"):
            return (f"osu! has a rate you generated selected ({name}). Select the original difficulty "
                    "to make more rates.")
        if m and self.select_map(m):
            extra = ""
            if n > 1:
                extra = (f"\n{n} identical-looking copies exist; picked the one in '{os.path.basename(os.path.dirname(m['path']))}'. "
                         "If that's wrong, remove the duplicate set or pick it manually.")
            return f"{verb}: {m['artist']} - {m['title']} [{m['version']}]{extra}"
        why = "it isn't an osu!mania map in this Songs folder" if not m else "it couldn't be shown in the list (try Rescan)"
        return (f"osu! has {name} selected, but I couldn't find it: {why}.\n"
                f"Detected file={sel['file']}, folder={sel['folder']}, id={sel['bid']}")

    def detect_current(self):
        if getattr(self, "_detecting", False):
            return
        self._detecting = True
        self.status.configure(text="Reading your selected osu! chart…")
        def work():
            try:
                self.q.put(("detected", current_selection()))
            except Exception as error:
                self.q.put(("detect_error", str(error)))
        threading.Thread(target=work, daemon=True).start()

    def toggle_follow(self):
        if not getattr(self,"compact_active",False):
            self.cfg["follow_osu"]=self.follow_var.get()
            save_json(CONFIG_PATH,self.cfg)
        self.update_follow_worker()
        if self.follow_var.get() and not self.busy:
            self.status.configure(text="Following osu! … pick a map in-game and it'll appear here.")

    def update_follow_worker(self):
        page=getattr(self,"conversion_page",None)
        enabled=self.follow_var.get() or (page is not None and page.winfo_exists() and page.follows_osu())
        enabled=bool(enabled)
        if enabled == getattr(self,"_follow_running",False):
            return
        self._follow_running=enabled
        self.follow_gen=getattr(self,"follow_gen",0)+1
        if not enabled:
            self._latest_osu_selection=None
            return
        gen=self.follow_gen

        def loop():
            last=None
            warned=False
            while self.follow_gen==gen:
                try:sel=current_selection()
                except (ValueError,OSError):sel=None
                if self.follow_gen!=gen:return
                if sel is None:
                    if not warned:self.q.put(("follow_err",gen))
                    warned=True
                    last=None
                else:
                    warned=False
                    key=tuple(sel.get(field) for field in
                              ("path","folder","file","bid","artist","title","version","md5"))
                    if key!=last:
                        last=key
                        self.q.put(("follow",sel,gen))
                time.sleep(1)

        threading.Thread(target=loop,daemon=True).start()

    # ---- options ---- #
    def _od_override(self):
        if not self.od_override_enabled.get():
            return None
        try:
            value = float(self.od_override_value.get())
        except ValueError:
            raise ValueError("OD must be a number between 0 and 10")
        if not math.isfinite(value) or not 0 <= value <= 10:
            raise ValueError("OD must be between 0 and 10")
        return value

    def _draw_chart_card(self):
        from tkinter import font as tkfont
        c = self.chart_canvas
        w = max(300, c.winfo_width())
        rates = self.parse_rates(silent=True) if hasattr(self, "rates_var") else []
        m = self.selected
        card_od = None
        ln_tag = ln_transform.mode_tag(*self._ln_settings()) if hasattr(self, "ln_mode_var") else ""
        if m:
            card_od = str(m['od'])
            if hasattr(self, "od_override_enabled") and self.od_override_enabled.get():
                try:
                    card_od = format(self._od_override(), "g")
                except ValueError:
                    card_od = "?"
        card_key = (
            w,
            id(self.background_image),
            m.get("path") if m else None,
            m.get("title") if m else None,
            m.get("version") if m else None,
            m.get("creator") if m else None,
            m.get("keys") if m else None,
            m.get("bpm") if m else None,
            card_od,
            ln_tag,
            tuple(rates),
        )
        if card_key == getattr(self, "_card_key", None):
            return
        self._card_key = card_key
        columns = max(1, (w - 40) // 76)
        c.delete("all")
        title = m["title"] if m else "Choose a chart to begin"
        title_item = c.create_text(22, 18, text=title, fill="white", anchor="nw",
                                   width=w-44, font=("Poppins", 24, "bold"))
        diff_y = c.bbox(title_item)[3] + 6
        badge_y = diff_y
        if m:
            diff_item = c.create_text(22, diff_y, text="‹ " + m["version"].strip(" <>‹›") + " ›",
                fill="white", anchor="nw", width=max(150,w-180), font=("Poppins",17,"bold"))
            badge_y = c.bbox(diff_item)[3] + 8
        label_y = badge_y + 46 if m else badge_y + 8
        rate_y = label_y + 28
        rows = max(1, math.ceil(len(rates) / columns)) if rates else 0
        h = rate_y + (rows-1)*48 + 38 + 18 if rates else label_y+38
        # Fixed 16:9 like osu! backgrounds; grow taller only if the content would not fit.
        h = max(h, round(w * 9 / 16))
        c.configure(height=h)
        from ui_components import chart_backdrop, draw_chart_pill
        self._card_pills = []
        image = chart_backdrop(self.background_image,w,h)
        self.card_image = ImageTk.PhotoImage(image)
        background=c.create_image(0,0,image=self.card_image,anchor="nw")
        c.tag_lower(background)
        c.create_text(w-22,diff_y,text="By "+m["creator"] if m else "",
                      fill="#eeeaf4",anchor="ne",font=("Poppins",13))
        if m:
            x=22
            # Created once: a Font per redraw gets garbage-collected on worker threads, which blocks on Tk.
            if not hasattr(self, "_badge_font"):
                self._badge_font = tkfont.Font(family="Poppins", size=14, weight="bold")
            badge_font = self._badge_font
            badges = [f"{m['keys']}K", f"{m['bpm']} BPM", f"OD {card_od}"]
            if ln_tag:
                badges.append(ln_tag)
            for idx, text in enumerate(badges):
                width = max(58, badge_font.measure(text) + 20)
                fill, outline = ("#7c5ce6", "#a58bff") if idx == 3 else ("#365eae", "#80a4ff")
                draw_chart_pill(c, self._card_pills, x, badge_y, width, 36, text, badge_font, fill, outline)
                x += width + 8
        c.create_text(22,label_y,text="Rates being created:" if rates else "Choose or enter rates below",
                      fill="white",anchor="nw",font=("Poppins",13))
        for i,rate in enumerate(rates):
            x=22+(i % columns)*76; y=rate_y+(i // columns)*48
            draw_chart_pill(c,self._card_pills,x,y,68,38,fmt_rate(rate),
                            ("Poppins",14,"bold"),"#805b17","#efd17a")

    def toggle_rate(self, r):
        cur = self.parse_rates(silent=True)
        val = float(r)
        cur = [x for x in cur if abs(x - val) > 1e-9] if any(abs(x - val) < 1e-9 for x in cur) else sorted(cur + [val])
        self.rates_var.set(", ".join(fmt_rate(x) for x in cur))

    def _ln_settings(self):
        mode = ln_transform.LN_LABEL_TO_MODE.get(self.ln_mode_var.get(), ln_transform.DEFAULT_MODE)
        density = ln_transform.LN_LABEL_TO_DENSITY.get(self.ln_density_var.get(), ln_transform.DEFAULT_DENSITY)
        gap = ln_transform.LN_LABEL_TO_GAP.get(self.ln_gap_var.get(), ln_transform.DEFAULT_GAP)
        return mode, density, gap

    def _ln_active(self):
        return self._ln_settings()[0] != "off"

    def toggle_original_rate(self):
        cur = self.parse_rates(silent=True)
        cur = [x for x in cur if abs(x - 1.0) > 1e-9] if any(abs(x - 1.0) < 1e-9 for x in cur) else sorted(cur + [1.0])
        self.rates_var.set(", ".join(fmt_rate(x) for x in cur))

    def _update_ln_controls(self):
        if not hasattr(self, "ln_detail_row"):
            return
        mode, _, _ = self._ln_settings()
        self.ln_density_menu.pack_forget()
        self.ln_gap_menu.pack_forget()
        self.use_1x_btn.pack_forget()
        if mode == "off":
            self.ln_detail_row.pack_forget()
            self.ln_hint.pack_forget()
            return
        self.ln_detail_row.pack(anchor="w", fill="x", pady=(6, 2), after=self.ln_row)
        if mode == "ln_to_notes":
            self.ln_param_label.configure(text="Note density")
            self.ln_density_menu.pack(side="left")
            self.ln_hint.configure(text="Head only strips holds to single taps; beat snaps fill holds with tap notes. 1× speed is allowed.")
        else:
            self.ln_param_label.configure(text="Release gap")
            self.ln_gap_menu.pack(side="left")
            self.ln_hint.configure(text="Extends tap notes into holds, leaving the chosen beat gap before the next note in the same column. 1× speed is allowed.")
        has_1x = any(abs(x - 1.0) < 1e-9 for x in self._split_rates()[0])
        self.use_1x_btn.configure(fg_color="#b88925" if has_1x else "#171c2c", hover_color="#d0a341" if has_1x else "#242d45")
        self.use_1x_btn.pack(side="left", padx=(10, 0))
        self.ln_hint.pack(anchor="w", after=self.ln_detail_row)

    def _split_rates(self):
        """Return (valid rates, ignored tokens) from the rates box."""
        allow_1x = self._ln_active() if hasattr(self, "ln_mode_var") else False
        out, ignored = [], []
        for tok in re.split(r"[,\s;]+", self.rates_var.get().strip()):
            if not tok:
                continue
            try:
                v = float(tok.rstrip("xX"))
                if 0.1 <= v <= 5 and (allow_1x or abs(v - 1) > 1e-9):
                    out.append(1.0 if abs(v - 1) <= 1e-9 else v)
                    continue
            except ValueError:
                pass
            ignored.append(tok)
        return list(dict.fromkeys(out)), ignored

    def parse_rates(self, silent=False):
        return self._split_rates()[0]

    def _on_rate_slider(self, value):
        self.rate_slider_value = round(value, 2)
        self._update_rate_slider_label()

    def _update_rate_slider_label(self):
        r = self.rate_slider_value
        bpm = f" · {round(float(self.selected['bpm']) * r)} BPM" if self.selected else ""
        self.rate_slider_label.configure(text=f"{fmt_rate(r)}×{bpm}")

    def add_slider_rate(self):
        rates = self.parse_rates(silent=True)
        allow_1x = self._ln_active() if hasattr(self, "ln_mode_var") else False
        if (allow_1x or abs(self.rate_slider_value - 1) > 1e-9) and not any(abs(x - self.rate_slider_value) < 1e-9 for x in rates):
            self.rates_var.set(", ".join(fmt_rate(x) for x in sorted(rates + [self.rate_slider_value])))

    def _bitrate(self):
        return int(self.bitrate_var.get().split()[0])

    def _update_bitrate_warning(self):
        self.bitrate_warning.configure(text="Above 192 kbps breaks osu! ranking criteria and may make the map too large to upload to Bancho."
                                       if self._bitrate() > DEFAULT_BITRATE else "")

    def on_options_changed(self):
        self._update_ln_controls()
        rates, ignored = self._split_rates()
        rule = "rates must be 0.1–5" if self._ln_active() else "rates must be 0.1–5 and not 1"
        self.rates_warning.configure(text=f"Ignored: {', '.join(ignored)} ({rule}, use a dot for decimals)" if ignored else "")
        self._update_rate_slider_label()
        self._draw_chart_card()
        for r, b in self.chip_btns.items():
            on = any(abs(x - float(r)) < 1e-9 for x in rates)
            b.configure(fg_color="#b88925" if on else "#2a2a36", hover_color="#d0a341" if on else "#363646", text_color="#ffffff")
        ok = True
        try:
            sample = rates[0] if rates else 1.25
            m = self.selected or dict(version="Insane", bpm=180, od="8")
            od = m.get("od", "8")
            override = self._od_override()
            ln_tag = ln_transform.mode_tag(*self._ln_settings()) if hasattr(self, "ln_mode_var") else ""
            names = [format_version(self.fmt_var.get(), m["version"], r, float(m["bpm"]),
                                    override if override is not None else scale_od(od, r) if self.od_var.get() else od,
                                    ln=ln_tag)
                     for r in (rates[:3] or [sample])]
            self.preview.configure(text="Preview:  " + "   |   ".join(names), text_color=ACCENT)
        except (KeyError, IndexError, ValueError) as e:
            ok = False
            self.preview.configure(text=f"Invalid format ({e})", text_color="#ff6666")
        self.gen_btn.configure(state="normal" if ok and rates and self.selected and not self.busy else "disabled")

    # ---- generate ---- #
    def on_generate(self):
        rates, m = self.parse_rates(), self.selected
        if not rates or not m or self.busy:
            return
        override = self._od_override()
        ln_mode, ln_density, ln_gap = self._ln_settings()
        self.cfg.update(
            od_override_enabled=self.od_override_enabled.get(),
            od_override=self.od_override_value.get(),
            format=self.fmt_var.get(),
            pitch=self.pitch_var.get(),
            od=self.od_var.get(),
            bitrate=self._bitrate(),
            rates=self.rates_var.get(),
            ln_mode=ln_mode,
            ln_density=ln_density,
            ln_gap=ln_gap,
        )
        save_json(CONFIG_PATH, self.cfg)
        self._hide_result_card()
        self.busy = True
        self.gen_btn.configure(state="disabled", text="Creating rates…")
        self._set_progress(0)
        self.log.configure(state="normal"); self.log.delete("1.0", "end"); self.log.configure(state="disabled")
        if getattr(self, "compact_active", False):
            self.compact.refresh()
        hp = self.compact.hp_value if getattr(self, "compact_active", False) else None
        fmt, pitch, odf, ff, br = self.fmt_var.get(), self.pitch_var.get(), self.od_var.get(), self.ffmpeg, self._bitrate()

        def work():
            outputs = []
            try:
                for n, _ in enumerate(generate(
                    m, rates, fmt, pitch, odf, lambda s: self.q.put(("log", s)), ff, override, hp,
                    result=outputs.append, bitrate=br,
                    ln_mode=ln_mode, ln_density=ln_density, ln_gap=ln_gap,
                ), 1):
                    self.q.put(("prog", n / len(rates)))
                self.q.put(("done", len(rates), outputs))
            except Exception as e:
                self.q.put(("error", str(e)))

        threading.Thread(target=work, daemon=True).start()

    def _show_result_card(self, title, subtitle, folder):
        self.last_output_folder = folder
        self.result_title.configure(text=title)
        self.result_sub.configure(text=subtitle)
        self.open_folder_btn.configure(state="normal" if folder else "disabled")
        self.result_card.grid(row=2, column=0, sticky="ew", padx=18, pady=(4, 6))

    def _hide_result_card(self):
        self.result_card.grid_remove()

    def open_last_output_folder(self):
        if self.last_output_folder and not open_folder(self.last_output_folder):
            self.status.configure(text=f"Could not open folder: {self.last_output_folder}")

    def _log(self, s):
        self.log.configure(state="normal")
        self.log.insert("end", s + "\n")
        self.log.see("end")
        self.log.configure(state="disabled")

    def _poll(self):
        try:
            while True:
                msg = self.q.get_nowait()
                k = msg[0]
                if k == "call":  # run a worker thread's UI update on the Tk thread
                    msg[1]()
                elif k == "log":
                    self._log(msg[1])
                elif k == "prog":
                    self._set_progress(msg[1])
                elif k == "done":
                    self._set_progress(1, finished=True)
                    self.busy = False
                    self.gen_btn.configure(text="Create rates")
                    outputs = msg[2] if len(msg) > 2 else []
                    self.last_outputs = outputs
                    created = sum(output['created'] for output in outputs)
                    reused = len(outputs) - created
                    if outputs:
                        message = (f"Created {created}; already existed {reused}. Press F5 in osu! song select."
                                   if created else f"All {reused} map(s) already exist; no new difficulty was added.")
                        for output in outputs:
                            self._log(f"{'Created' if output['created'] else 'Already exists'}: {output['version']}\nSaved at: {output['path']}")
                        folder = os.path.dirname(outputs[0]["path"])
                        title = (f"Created {created} rate{'s' if created != 1 else ''}"
                                 if created else f"All {reused} rate{'s' if reused != 1 else ''} already existed")
                        sub = f"{os.path.basename(folder)} · Press F5 in osu! song select"
                        self._show_result_card(title, sub, folder)
                    else:
                        message = "Conversion finished."
                    self.status.configure(text=message)
                    self.on_options_changed()
                    if created or getattr(self, '_scan_selection', None):
                        self.start_scan(completion_message=message)
                elif k == "error":
                    self._hide_result_card()
                    self._set_progress(self.progress.get(), failed=True)
                    self.logs_expanded = True
                    self._apply_logs()
                    self.busy = False
                    self.gen_btn.configure(text="Create rates")
                    self._log("ERROR: " + msg[1])
                    self.status.configure(text="Conversion failed: " + msg[1])
                    self.on_options_changed()
                elif k == "detected":
                    self._detecting = False
                    self.status.configure(text=self.apply_selection(msg[1], "Selected") if msg[1] else
                        "No selected chart detected. Start osu!stable and select a chart. tosu also works as a fallback.")
                elif k == "detect_error":
                    self._detecting = False
                    self.status.configure(text=f"Detection failed: {msg[1]}")
                elif k == "follow":
                    if len(msg)>2 and msg[2]!=self.follow_gen:
                        continue
                    selection = self._latest_osu_selection = msg[1]
                    page=getattr(self,"conversion_page",None)
                    if page is not None and page.winfo_exists():
                        page.follow_selection(selection)
                    if not self.follow_var.get():
                        continue
                    found, _ = match_selection(self.maps, selection, self.songs_dir)
                    key = tuple(selection.get(field) for field in ('folder', 'file', 'path', 'title', 'version'))
                    if not found and self.songs_dir and key != getattr(self, '_missing_scan_key', None):
                        self._missing_scan_key = key
                        self._scan_selection = selection
                        if not self.busy:
                            self.start_scan()
                    else:
                        self.status.configure(text=self.apply_selection(selection, "Following osu!"))
                elif k == "follow_err":
                    if len(msg)>1 and msg[1]!=self.follow_gen:
                        continue
                    self._latest_osu_selection=None
                    if not self.follow_var.get() or self.busy or not self.songs_dir:
                        continue
                    self.status.configure(text="No selected chart detected. Start osu!stable and select a chart. tosu also works as a fallback.")
                elif k == "scanprog":
                    label=f"Scanning… {msg[1]}/{msg[2]} folders"
                    self.setup_progress(label,msg[1]/max(1,msg[2]))
                    self.count_lbl.configure(text=label)
                elif k == "scandone":
                    self.busy = False
                    self.maps, st = msg[1], msg[2]
                    self.setup_progress(f"Scan complete: {st['mania']} osu!mania difficulties found.",1,done=True)
                    page=getattr(self,"conversion_page",None)
                    if page is not None and page.winfo_exists():
                        page.follow_selection(getattr(self,"_latest_osu_selection",None))
                    self.refresh_list()
                    selected_path = getattr(self, '_scan_selected_path', None)
                    if selected_path:
                        selected_map = next((m for m in self.maps if m['path'] == selected_path), None)
                        if selected_map:
                            self.select_map(selected_map)
                    txt = f"Songs: {self.songs_dir}\n{st['folders']} folders, {st['files']} .osu files, {st['mania']} mania difficulties"
                    if st["mania"] == 0:
                        txt += ("\nNo mania maps found - is this the right folder? Use Browse… to pick the Songs folder."
                                if st["files"] == 0 else "\nFound maps but none are osu!mania.")
                    if not self.ffmpeg:
                        txt += "\n(ffmpeg missing - audio can't be made)"
                    pending = getattr(self, '_scan_selection', None)
                    self._scan_selection = None
                    if pending:
                        txt = self.apply_selection(pending, 'Following osu!')
                    self.status.configure(text=getattr(self, '_scan_status', None) or txt)
                    self._scan_status = None
                    self.on_options_changed()
                elif k == "scanerr":
                    self.busy = False
                    self.setup_progress(f"Scan failed: {msg[1]}",0,done=True)
                    self.status.configure(text=f"Scan failed: {msg[1]}")
        except queue.Empty:
            pass
        if getattr(self, "compact_active", False):
            self.compact.refresh()
        self._poll_job = self.after(100, self._poll)


if __name__ == "__main__":
    App().mainloop()
