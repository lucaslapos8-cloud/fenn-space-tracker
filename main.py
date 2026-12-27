"""Space Tracker: what ate my free space?

Every few hours it writes down how big the folders and big files of each drive
are (space.cs does that in the background, in a few seconds). Comparing two of
those snapshots shows what grew. The page shows the top of it, the bubble map
(a window of its own) shows all of it and can move things to the Recycle Bin.
"""

import ctypes
import gzip
import os
import re
import string
import sys
import threading
import time

import fenn
import memtrim
import space

for _stream in (sys.stdin, sys.stdout):
    try:
        _stream.reconfigure(encoding="utf-8")
    except (AttributeError, ValueError):
        pass

HERE = os.path.dirname(os.path.abspath(__file__))
FENN_CONFIG = os.path.join(os.environ.get("APPDATA", ""), "Fenn", "config.toml")
app = fenn.Plugin()

DEFAULTS = {"every": 3, "drives": "all", "period": 48, "tell": 10, "told_at": 0, "told_free": 0,
            "look": "fenn;#7C5CFF;auto;70;1"}         # theme; own colour; background; glow; bubbles by kind (Theme in space.cs)
EVERY = [("1 hour", 1), ("3 hours", 3), ("6 hours", 6), ("Once a day", 24)]
TELL = [("Never", 0), ("5 GB", 5), ("10 GB", 10), ("20 GB", 20), ("50 GB", 50)]
PERIODS = [("24 hours", 24), ("2 days", 48), ("3 days", 72), ("7 days", 168), ("30 days", 720)]
GB = 1 << 30
MIN_GAP = 600           # the free space is looked at every ten minutes
settings = {**DEFAULTS, **app.load("settings", {})}
SYSTEM = (os.environ.get("SystemDrive") or "C:")[:2].upper()
state = {"scanning": "", "trouble": "", "news": "", "page": False}
sums = {}               # the last comparison for the page
tries = {}              # drive -> when a snapshot was tried last
_k32 = ctypes.windll.kernel32


def save():
    app.save("settings", settings)


def all_drives():
    """The built-in drives, the one with Windows first."""
    out = []
    mask = _k32.GetLogicalDrives()
    for i, c in enumerate(string.ascii_uppercase):
        if mask >> i & 1 and _k32.GetDriveTypeW(c + ":\\") == 3 and space_of(c + ":"):
            out.append(c + ":")
    out.sort(key=lambda d: (d != SYSTEM, d))
    return out


def drives():
    """Those that are watched. The others aren't even asked for their size: that could wake a sleeping hard disk."""
    return all_drives() if settings["drives"] == "all" else [SYSTEM] if space_of(SYSTEM) else []


def space_of(drive):
    """(free, size) in bytes, or None."""
    free, size = ctypes.c_ulonglong(0), ctypes.c_ulonglong(0)
    if not _k32.GetDiskFreeSpaceExW(drive + "\\", None, ctypes.byref(size), ctypes.byref(free)) or not size.value:
        return None
    return free.value, size.value


def gb(n):
    """Like Windows shows it: 1 GB is 1024 MB."""
    n = abs(n) / GB
    return "%.0f GB" % n if n >= 99.95 else "%.1f GB" % n if n >= 0.995 else "%.0f MB" % (n * 1024)


# ---------------------------------------------------------------------------
# The free space over time: free-C.txt, "time bytes" per line

def free_file(drive):
    return os.path.join(app.data_dir, "free-%s.txt" % drive[0])


def free_history(drive):
    out = []
    try:
        with open(free_file(drive), encoding="ascii", errors="replace") as f:
            for line in f:
                p = line.split()
                if len(p) == 2 and p[0].isdigit() and p[1].isdigit():
                    out.append((int(p[0]), int(p[1])))
    except OSError:
        pass
    return out


last_free = {}


def note_free():
    """Writes the free space down when it moved, and at least once an hour. Two months are kept."""
    now = int(time.time())
    for d in drives():
        s = space_of(d)
        if d not in last_free:
            h = free_history(d)
            if h and h[0][0] < now - 62 * 86400:
                h = [x for x in h if x[0] > now - 60 * 86400]
                try:
                    with open(free_file(d) + ".new", "w", encoding="ascii") as f:
                        f.writelines("%d %d\n" % x for x in h)
                    os.replace(free_file(d) + ".new", free_file(d))
                except OSError:
                    pass
            last_free[d] = h[-1] if h else (0, 0)
        t, f = last_free[d]
        if now - t >= 3600 or abs(s[0] - f) > 50 << 20:
            last_free[d] = (now, s[0])
            try:
                with open(free_file(d), "a", encoding="ascii") as out:
                    out.write("%d %d\n" % last_free[d])
            except OSError:
                pass


def recall():
    """What Windows wrote down itself, for the time before this plugin was here and while it wasn't running."""
    def work():
        for d in drives():
            try:
                rows = space.past(app.data_dir, d)
            except Exception as e:
                app.log("the past of %s: %s" % (d, type(e).__name__), "warn")
                continue
            if rows:
                app._inbox.put({"type": "past", "drive": d, "rows": rows})
    threading.Thread(target=work, daemon=True).start()


@app.on_message("past")
def on_past(msg):
    d, old = msg["drive"], time.time() - 60 * 86400
    own = free_history(d)
    seen = [t for t, _ in own]
    new, k = [], 0
    for t, f, _ in msg["rows"]:         # both are in order: only where nothing of our own is within the hour
        while k < len(seen) and seen[k] < t - 3600:
            k += 1
        if t > old and (k >= len(seen) or seen[k] > t + 3600) and t < time.time():
            new.append((t, f))
    try:
        if new:
            with open(free_file(d) + ".new", "w", encoding="ascii") as out:
                out.writelines("%d %d\n" % x for x in sorted(own + new))
            os.replace(free_file(d) + ".new", free_file(d))
        page = os.path.join(app.data_dir, "page-%s.txt" % d[0])
        with open(page + ".new", "w", encoding="ascii") as out:
            out.writelines("%d %d\n" % (t, p) for t, _, p in msg["rows"] if t > old and p)
        os.replace(page + ".new", page)
    except OSError as e:
        app.log("the past of %s: %s" % (d, e), "warn")
    if d == SYSTEM:
        count()


def free_then(drive, hours):
    """The free space that long ago, or None when nobody watched yet."""
    want = time.time() - hours * 3600
    best = None
    for t, f in free_history(drive):
        if t <= want + 60:
            best = (t, f)
    return best[1] if best and best[0] > want - 3 * 86400 else None


# ---------------------------------------------------------------------------
# Snapshots

def snaps(drive):
    d = os.path.join(app.data_dir, "snaps")
    try:
        found = [re.match(r"%s-(\d+)\.gz$" % drive[0], n) for n in os.listdir(d)]
    except OSError:
        return []
    return sorted(int(m[1]) for m in found if m)


def thin(drive, now=None):
    """Keeps all of the last three days (one per half hour), then one a day for a month, then one a week for half a year."""
    now = now or time.time()
    kept, out = set(), []
    for t in reversed(snaps(drive)):
        age = (now - t) / 86400
        slot = ("h", t // 1800) if age < 3 else ("d", t // 86400) if age < 32 else ("w", t // 604800) if age < 184 else None
        if slot is None or slot in kept:
            out.append(t)
        else:
            kept.add(slot)
    if len(out) and len(out) == len(snaps(drive)):
        out = out[1:]
    for t in out:
        try:
            os.remove(os.path.join(app.data_dir, "snaps", "%s-%d.gz" % (drive[0], t)))
        except OSError:
            pass
    return out


def busy_screen():
    """True while a game, a film or a presentation is full screen."""
    n = ctypes.c_int(0)
    try:
        ctypes.windll.shell32.SHQueryUserNotificationState(ctypes.byref(n))
    except (OSError, AttributeError):
        return False
    return n.value in (2, 3, 4)


_took = {}


def slow(drive):
    """A hard disk can take minutes for one look. Those get one a day."""
    s = snaps(drive)
    if s and (drive, s[-1]) not in _took:
        try:
            with gzip.open(os.path.join(app.data_dir, "snaps", "%s-%d.gz" % (drive[0], s[-1])), "rt", encoding="utf-8") as f:
                _took[(drive, s[-1])] = float(f.readline().split("\t")[6])
        except (OSError, EOFError, ValueError, IndexError):
            _took[(drive, s[-1])] = 0.0
    return bool(s) and _took[(drive, s[-1])] > 40


def due():
    now = time.time()
    for d in drives():
        s = snaps(d)
        if (not s or now - s[-1] >= (max(24, settings["every"]) if slow(d) else settings["every"]) * 3600 - 60) and now - tries.get(d, 0) > 1800:
            return d
    return None


def look(drive):
    """One snapshot on another thread."""
    state["scanning"], tries[drive] = drive, time.time()
    draw()

    def work():
        try:
            ok, why = space.scan(app.data_dir, drive, int(time.time())), ""
        except Exception as e:
            ok, why = False, str(e)
        app._inbox.put({"type": "looked", "drive": drive, "ok": ok, "why": why})
    threading.Thread(target=work, daemon=True).start()


@app.on_message("looked")
def on_looked(msg):
    state["scanning"] = ""
    if not msg["ok"] and msg["drive"] not in drives():
        pass            # switched off while it was looking
    elif msg["ok"]:
        state["trouble"] = ""
        thin(msg["drive"])
        if msg["drive"] == SYSTEM:
            count()
    else:
        state["trouble"] = msg["why"] or "drive %s couldn\u2019t be read" % msg["drive"]
        app.log("snapshot of %s: %s" % (msg["drive"], state["trouble"]), "warn")
    draw()


def count(hours=None, then="summed"):
    """The comparison, on another thread."""
    hours = hours or settings["period"]

    def work():
        try:
            r = space.summary(app.data_dir, SYSTEM, hours)
        except Exception as e:
            r = {"error": str(e)}
        app._inbox.put({"type": then, "hours": hours, "sum": r})
    threading.Thread(target=work, daemon=True).start()


@app.on_message("summed")
def on_summed(msg):
    if msg["hours"] == settings["period"]:
        sums.clear()
        sums.update(msg["sum"] or {})
        draw()


# ---------------------------------------------------------------------------
# A word when a lot went away

def lost():
    """How much less is free on the system drive than a day ago (or since it was said last)."""
    s, then = space_of(SYSTEM), free_then(SYSTEM, 24)
    if not s:
        return 0
    if time.time() - settings["told_at"] < 86400:
        then = settings["told_free"]        # said already: only what went since then counts
    return then - s[0] if then else 0


def maybe_tell():
    if not settings["tell"] or lost() < settings["tell"] * GB or busy_screen():
        return
    settings.update(told_at=int(time.time()), told_free=space_of(SYSTEM)[0], tell_lost=lost_text())
    save()
    count(24, "tell")


def lost_text():
    return gb(lost()) + " less since yesterday"


@app.on_message("tell")
def on_tell(msg):
    words = settings.pop("tell_lost", "") or "A lot of space went away"
    top = next((x for x in (msg["sum"] or {}).get("grew") or [] if x["special"] != "rest"), None)
    more = "Mostly %s, +%s" % (top["title"], gb(top["delta"])) if top and top["delta"] > GB / 4 else "Click to see what grew"
    state["news"] = words
    app.badge_glyph("chart-donut")
    app.active(True)
    window.nudge(place(), words, more, look_line())
    draw()


def place():
    """Where Fenn's island is: side, monitor, margin, notch."""
    cfg = {}
    try:
        with open(FENN_CONFIG, encoding="utf-8") as f:
            for line in f:
                if line.startswith("["):
                    break
                m = re.match(r'\s*(\w+)\s*=\s*"?([^"#\n]*)"?', line)
                if m:
                    cfg[m[1]] = m[2].strip().lower()
    except OSError:
        pass
    side, mon = cfg.get("placement", "center"), cfg.get("monitor", "primary")
    try:
        margin = max(0.0, min(64.0, float(cfg.get("margin", 0))))
    except ValueError:
        margin = 0.0
    return [side if side in ("left", "right") else "center", "cursor" if "cursor" in mon or "follow" in mon else "secondary" if "second" in mon else "primary", "%g" % margin, "1" if cfg.get("shape") == "notch" else "0"]


def fenn_config():
    """The keys at the top of Fenn's config.toml, as text."""
    cfg = {}
    try:
        with open(FENN_CONFIG, encoding="utf-8") as f:
            for line in f:
                if line.startswith("["):
                    break
                m = re.match(r'\s*(\w+)\s*=\s*"?([^"\n]*)"?', line)
                if m:
                    cfg[m[1]] = m[2].strip()
    except OSError:
        pass
    return cfg


def fenn_glass():
    """The colour of Fenn's glass when somebody chose one: in its settings, or with a theme file. "" for Fenn's own."""
    cfg = fenn_config()
    m = re.match(r"#[0-9a-fA-F]{6}", cfg.get("background_hex", ""))
    if m:
        return m[0]
    pack = cfg.get("theme_pack", "")
    if pack and pack != "fenn" and re.match(r"[\w .-]+$", pack):
        themes = os.path.join(os.path.dirname(FENN_CONFIG), "themes")
        for path in (os.path.join(themes, pack + ".toml"), os.path.join(themes, pack, "theme.toml")):
            try:
                with open(path, encoding="utf-8") as f:
                    m = re.search(r'^\s*glass\s*=\s*\[[^\]]*"(#[0-9a-fA-F]{6})[0-9a-fA-F]{0,2}"\s*\]', f.read(), re.M)
                if m:
                    return m[1]
            except OSError:
                pass
    return ""


def accent():
    return app.accent[:7] if re.match(r"#[0-9a-fA-F]{6}", app.accent or "") else "#7C5CFF"


def look_line():
    return ";".join((settings["look"], accent(), fenn_glass()))


def read_news():
    if state["news"]:
        state["news"] = ""
        app.clear_badge()
        app.active(False)
        draw()


# ---------------------------------------------------------------------------
# The bubble map

window = space.Window(app.data_dir, lambda line: app._inbox.put({"type": "map", "line": line}))


def open_map(drive=None):
    read_news()
    window.open(app.dark, drive or SYSTEM, settings["period"], look_line(), drives())


@app.on_message("map")
def on_map(msg):
    f = msg["line"].split("|")
    if f[0] == "nudge":
        if f[1] == "clicked":
            open_map()
    elif f[0] == "period" and f[1].isdigit() and int(f[1]) in dict((h, n) for n, h in PERIODS):
        settings["period"] = int(f[1])
        save()
        count()
    elif f[0] == "look" and re.match(r"[a-z]+;#[0-9a-fA-F]{6};[a-z]+;\d+;[01]$", f[1]):
        settings["look"] = f[1]
        save()
    elif f[0] in ("scanned", "deleted", "emptied"):
        note_free()
        if f[0] == "scanned":
            thin(f[1])
        count()
    elif f[0] == "failed":
        state["trouble"] = space.d64(f[1])
        app.log(state["trouble"], "error")
    elif f[0] == "error":
        app.log("map: " + msg["line"][:400], "warn")
    draw()


# ---------------------------------------------------------------------------
# Fenn: the tile and the page

COLORS = ["#7C89A8", "#5B7CFA", "#F0924C", "#8E5BEF", "#36B6E8", "#35BE93", "#9AA0AC", "#646B7D"]
ICONS = ["windows-logo", "app-window", "clock-counter-clockwise", "game-controller", "folder", "wrench", "trash", "eye-slash"]


def change():
    """(words, colour) for the change of the free space over the chosen time."""
    s, then = space_of(SYSTEM), free_then(SYSTEM, settings["period"])
    if s and then is not None:
        d = then - s[0]
        return ("%s less" % gb(d), "orange") if d > 100 << 20 else ("%s more" % gb(d), "green") if d < -(100 << 20) else ("no change", "dim")
    if sums.get("mode") == "dates":
        return "%s of new files" % gb(sums["delta"]), "orange" if sums["delta"] > GB else "dim"
    return "", "dim"


def span():
    return next((n for n, h in PERIODS if h == settings["period"]), "2 days")


def tile_view():
    s = space_of(SYSTEM)
    if not s:
        return fenn.icon("chart-donut", size=22, color="dim")
    words, color = (state["news"], "orange") if state["news"] else change()
    return fenn.row([fenn.ring(1 - s[0] / s[1], size=26, color="orange" if s[0] < s[1] * 0.1 else "accent"),
                     fenn.column([fenn.text(gb(s[0]) + " free", bold=True, wrap=False), fenn.text(words or "Space Tracker", size="small", color=color, wrap=False)], gap=0)], gap=10, align="center")


def page_view():
    small = lambda t: fenn.text(t, size="small", color="faint", wrap=True)
    s = space_of(SYSTEM) or (0, 1)
    words, color = change()
    p = [fenn.row([fenn.column([fenn.text(gb(s[0]) + " free", size="title", bold=True), fenn.text(words + (" than " + span() + " ago" if words.endswith(("less", "more")) else " in " + span() if words else ""), size="small", color=color)], gap=0),
                   fenn.spacer(), fenn.button("map", label="Bubble map", icon="chart-donut", primary=True)], gap=8, align="center"),
         fenn.chips("period", [n for n, _ in PERIODS], [h for _, h in PERIODS].index(settings["period"]) if settings["period"] in [h for _, h in PERIODS] else 1)]
    if state["trouble"]:
        p.append(fenn.text(state["trouble"], size="small", color="accent", wrap=True))
    grew = [x for x in sums.get("grew") or [] if x["delta"] > 1 << 20][:7]
    if grew:
        top = max(x["delta"] for x in grew)
        for x in grew:
            c = COLORS[x["kind"]] if x["special"] == "" else COLORS[7]
            p.append(fenn.row([fenn.icon(ICONS[x["kind"]], size=16, color=c, fill=True), fenn.text(x["title"][:34], wrap=False), fenn.spacer(), fenn.progress(x["delta"] / top, color=c, width=90), fenn.text("+" + gb(x["delta"]), bold=True, wrap=False)], gap=8, align="center"))
        less = [x for x in sums.get("shrank") or [] if x["special"] in ("", "gone")][:1]
        if less:
            p.append(small("Got smaller: %s, \u2212%s" % (less[0]["title"], gb(less[0]["delta"]))))
    elif sums:
        p.append(fenn.text("Nothing grew.", color="dim"))
    else:
        p.append(fenn.text("Looking at your drive for the first time\u2026", color="dim"))
    if sums.get("mode") == "dates" and sums.get("then", -1) >= 0:
        p.append(small("%s were free then. New files go by their dates, as that was before Space Tracker was here." % gb(sums["then"])))
    elif sums.get("mode") == "dates":
        p.append(small("By the dates of the files, until it has watched that long. What older files grew by isn\u2019t in it yet."))
    kept = sum(len(snaps(d)) for d in drives())
    at = snaps(SYSTEM)
    p += [fenn.divider(), fenn.column([fenn.text("Tell me when I lose in a day", size="small", color="dim"), fenn.chips("tell", [n for n, _ in TELL], [v for _, v in TELL].index(settings["tell"]) if settings["tell"] in [v for _, v in TELL] else 2)], gap=4),
          fenn.column([fenn.text("Look at the drives every", size="small", color="dim"), fenn.chips("every", [n for n, _ in EVERY], [v for _, v in EVERY].index(settings["every"]) if settings["every"] in [v for _, v in EVERY] else 1)], gap=4),
          fenn.toggle("drives", settings["drives"] == "all", label="All built-in drives, not only " + SYSTEM),
          small("%s %d snapshot%s kept, all on this PC only." % ("Looking at %s now." % state["scanning"] if state["scanning"] else "Last look: %s." % time.strftime("%H:%M", time.localtime(at[-1])) if at else "", kept, "" if kept == 1 else "s"))]
    return fenn.column(p, gap=10, scroll=True)


def draw():
    app.tile(tile_view())
    app.page(page_view(), actions=[{"id": "look", "icon": "arrow-clockwise", "tooltip": "Look at the drives now"}])


@app.on("map")
def on_open_map(e):
    open_map()


@app.on("look")
def on_look(e):
    if not state["scanning"]:
        look(SYSTEM)


def choice(i, values, then=lambda: None):
    @app.on(i)
    def _(e):
        settings[i] = values[e["value"]["index"]][1]
        save()
        then()
        draw()


choice("period", PERIODS, lambda: count())
choice("tell", TELL)
choice("every", EVERY)


@app.on("drives")
def on_drives(e):
    settings["drives"] = "all" if e.get("value") else "system"
    save()
    if settings["drives"] == "all":
        recall()
    elif state["scanning"] not in ("", SYSTEM):
        space.stop_scan(state["scanning"])
    window.send("drives|" + ",".join(drives()))
    draw()


@app.on_message("page_open")
def on_page_open(msg):
    state["page"] = True
    read_news()
    draw()


@app.on_message("page_close")
def on_page_close(msg):
    state["page"] = False


@app.on_message("theme")
def on_theme(msg):
    window.send("fenn|%d|%s|%s" % (app.dark, accent(), fenn_glass()))
    draw()


started = time.time()


@app.every(60)
def minute():
    if time.time() - last_note[0] >= MIN_GAP - 5:
        last_note[0] = time.time()
        note_free()
        maybe_tell()
        draw()
    if not state["scanning"] and time.time() - started > 45 and not busy_screen():
        d = due()
        if d:
            look(d)


last_note = [0.0]
_stamps = {f: os.path.getmtime(os.path.join(HERE, f)) for f in os.listdir(HERE) if f.endswith((".py", ".cs", ".ico"))}


@app.every(2)
def check_code():
    """Restarts (Fenn starts the plugin again after it exits) when its code changes, at most every 25 seconds."""
    for f, t in _stamps.items():
        try:
            if os.path.getmtime(os.path.join(HERE, f)) != t:
                mark = os.path.join(app.data_dir, "reloaded")
                if os.path.exists(mark) and time.time() - os.path.getmtime(mark) < 25:
                    return
                open(mark, "w").close()
                app.stop()
                return
        except OSError:
            pass


if __name__ == "__main__":
    note_free()
    last_note[0] = time.time()
    draw()
    if snaps(SYSTEM):
        count()
    else:
        look(SYSTEM)
    recall()
    memtrim.start()
    try:
        app.run()
    finally:
        window.close()
