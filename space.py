"""Builds space.cs on this PC and runs it: for a snapshot, for the numbers, for
the bubble map and for a word from the island. Nothing of it stays running."""

import base64
import hashlib
import json
import os
import subprocess
import sys
import threading

HERE = os.path.dirname(os.path.abspath(__file__))
NO_WINDOW = 0x08000000
REFS = ["System.dll", "System.Core.dll", "System.Xaml.dll", "System.Web.Extensions.dll", "System.Windows.Forms.dll", "System.Drawing.dll"]
WPF = ["PresentationFramework.dll", "PresentationCore.dll", "WindowsBase.dll"]
_building = threading.Lock()
scanning = {}           # the look at a drive that is under way


def e64(s):
    return base64.b64encode((s or "").encode("utf-8")).decode("ascii")


def d64(s):
    try:
        return base64.b64decode(s).decode("utf-8", "replace")
    except ValueError:
        return ""


def build(data_dir):
    """Compiles space.cs into <data>/bin/spacetracker-<hash>.exe, once per version of it."""
    with _building:
        icon, code = os.path.join(HERE, "space.ico"), b""
        for name in ("space.cs", "space.ico"):
            with open(os.path.join(HERE, name), "rb") as f:
                code += f.read()
        tag = hashlib.sha1(code).hexdigest()[:10]
        bindir = os.path.join(data_dir, "bin")
        os.makedirs(bindir, exist_ok=True)
        exe = os.path.join(bindir, "spacetracker-%s.exe" % tag)
        if os.path.exists(exe):
            return exe
        windir = os.environ.get("WINDIR", r"C:\Windows")
        base = os.path.join(windir, "Microsoft.NET", "Framework64", "v4.0.30319")
        if not os.path.exists(os.path.join(base, "csc.exe")):
            raise RuntimeError("Windows' C# compiler (.NET Framework 4) is missing")
        tmp = os.path.join(bindir, "spacetracker-%s.new.exe" % tag)
        args = [os.path.join(base, "csc.exe"), "-nologo", "-target:winexe", "-optimize+", "-platform:x64", "-warn:0", "-win32icon:" + icon, "-out:" + tmp]
        args += ["-r:" + os.path.join(base, r) for r in REFS] + ["-r:" + os.path.join(base, "WPF", r) for r in WPF]
        r = subprocess.run(args + [os.path.join(HERE, "space.cs")], capture_output=True, timeout=120, creationflags=NO_WINDOW, cwd=bindir, stdin=subprocess.DEVNULL)
        if r.returncode != 0 or not os.path.exists(tmp):
            sys.stderr.write("space tracker: compile failed\n%s\n" % r.stdout.decode("mbcs", "replace")[-1500:])
            raise RuntimeError("the space program could not be compiled")
        os.replace(tmp, exe)
        for name in os.listdir(bindir):
            if name.startswith(("space-", "spacetracker-")) and name.endswith(".exe") and name != os.path.basename(exe):
                try:
                    os.remove(os.path.join(bindir, name))
                except OSError:
                    pass
        return exe


def run(data_dir, *args, timeout=60):
    r = subprocess.run([build(data_dir)] + [str(a) for a in args], capture_output=True, timeout=timeout, creationflags=NO_WINDOW, stdin=subprocess.DEVNULL)
    return r.returncode, r.stdout.decode("utf-8", "replace").strip()


def scan(data_dir, drive, at):
    """One snapshot, in Windows' background mode: whatever else runs goes first."""
    snaps = os.path.join(data_dir, "snaps")
    os.makedirs(snaps, exist_ok=True)
    file = os.path.join(snaps, "%s-%d.gz" % (drive[0], at))
    p = subprocess.Popen([build(data_dir), "scan", drive, file, "2", "1", "tied"], stdin=subprocess.PIPE, stdout=subprocess.DEVNULL, creationflags=NO_WINDOW)      # tied: it ends when this plugin does
    scanning.update(drive=drive, proc=p)
    try:
        return p.wait(1800) == 0
    except subprocess.TimeoutExpired:
        p.kill()
        return False
    finally:
        scanning.clear()
        p.stdin.close()
        if p.poll() != 0:
            try:
                os.remove(file + ".new")
            except OSError:
                pass


def stop_scan(drive):
    """Ends a look at this drive that is under way."""
    p = scanning.get("proc")
    if p and scanning.get("drive") == drive:
        p.kill()


def past(data_dir, drive):
    """[(time, free, page file)] of the last weeks, from Windows' own log."""
    code, out = run(data_dir, "past", drive)
    rows = [line.split() for line in out.splitlines()] if code == 0 else []
    return [tuple(int(x) for x in r) for r in rows if len(r) == 3 and all(x.isdigit() for x in r)]


def summary(data_dir, drive, hours):
    code, out = run(data_dir, "sum", data_dir, drive, hours or "all")
    try:
        return json.loads(out) if code == 0 else {}
    except ValueError:
        return {}


class Window(object):
    """The bubble map while it is open. `got(line)` runs on another thread."""

    def __init__(self, data_dir, got):
        self.data_dir, self.got, self.proc = data_dir, got, None

    def send(self, line):
        p = self.proc
        if p and p.poll() is None:
            try:
                p.stdin.write((line + "\n").encode("utf-8"))
                p.stdin.flush()
            except (OSError, ValueError):
                pass

    def open(self, dark, drive, hours, look, drives):
        p = self.proc
        if p and p.poll() is None:
            try:
                p.stdin.write(b"front\n")
                p.stdin.flush()
                return
            except (OSError, ValueError):
                pass
        threading.Thread(target=self._run, args=(["window", self.data_dir, "1" if dark else "0", drive, str(hours), look, ",".join(drives)],), daemon=True).start()

    def nudge(self, place, words, more, look):
        threading.Thread(target=self._run, args=(["nudge"] + place + [e64(words), e64(more), look], True), daemon=True).start()

    def _run(self, args, aside=False):
        try:
            p = subprocess.Popen([build(self.data_dir)] + args, stdin=subprocess.PIPE, stdout=subprocess.PIPE, creationflags=NO_WINDOW)
        except (OSError, RuntimeError, subprocess.SubprocessError) as e:
            self.got("failed|" + e64(str(e)))
            return
        if not aside:
            self.proc = p
        for raw in p.stdout:
            line = raw.decode("utf-8", "replace").strip()
            if line:
                self.got(("nudge|" if aside else "") + line)
        p.wait()

    def close(self):
        p = self.proc
        if p and p.poll() is None:
            p.terminate()
