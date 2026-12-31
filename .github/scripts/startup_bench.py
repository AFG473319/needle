"""Measures Needle startup time in the off-screen harness and compares two builds.

Creates a synthetic tagged library, builds a library database once, then alternates
runs of both executables (fresh copy of the database per run) and reports the time
from process start until the harness answers the first `hello` command.
"""

import argparse
import json
import os
import shutil
import sqlite3
import statistics
import struct
import subprocess
import sys
import tempfile
import time


def make_wav(path, title, artist, album, track_number):
    sample_rate = 8000
    frames = 400
    data = bytes([128]) * frames

    def chunk(chunk_id, payload):
        pad = b"\x00" if len(payload) % 2 else b""
        return chunk_id + struct.pack("<I", len(payload)) + payload + pad

    fmt = struct.pack("<HHIIHH", 1, 1, sample_rate, sample_rate, 1, 8)
    info = b"INFO"
    tags = [(b"INAM", title), (b"IART", artist), (b"IPRD", album), (b"ITRK", str(track_number))]
    for tag_id, text in tags:
        if text:
            info += chunk(tag_id, text.encode("utf-8") + b"\x00")
    body = b"WAVE" + chunk(b"fmt ", fmt) + chunk(b"LIST", info) + chunk(b"data", data)
    with open(path, "wb") as handle:
        handle.write(b"RIFF" + struct.pack("<I", len(body)) + body)


def make_library(root):
    os.makedirs(root, exist_ok=True)
    count = 0
    for index in range(260):
        album_index = index // 10
        artist = f"Artist {album_index // 2 + 1}"
        album = "" if album_index % 7 == 6 else f"Album {album_index + 1} (Official Audio)"
        title = f"Track {index + 1} [Official Audio] (320kbps)"
        make_wav(os.path.join(root, f"{index + 1:03d}.wav"), title, artist, album, index % 10 + 1)
        count += 1
    return count


class Session:
    def __init__(self, exe, data_dir):
        self.proc = subprocess.Popen(
            [exe, "--harness", "--data-dir", data_dir],
            stdin=subprocess.PIPE,
            stdout=subprocess.PIPE,
            stderr=subprocess.DEVNULL,
            text=True,
            bufsize=1,
        )

    def send(self, payload):
        self.proc.stdin.write(json.dumps(payload) + "\n")
        self.proc.stdin.flush()
        line = self.proc.stdout.readline()
        if not line:
            raise RuntimeError("Needle closed the harness pipe")
        return json.loads(line)

    def close(self):
        try:
            self.send({"cmd": "exit"})
        except Exception:
            pass
        try:
            self.proc.wait(timeout=15)
        except Exception:
            self.proc.kill()


def build_fixture_database(exe, data_dir, library_dir, track_count):
    os.makedirs(data_dir, exist_ok=True)
    session = Session(exe, data_dir)
    try:
        reply = session.send({"cmd": "set", "property": "MusicFolder", "value": library_dir})
        if not reply.get("ok"):
            raise RuntimeError(f"Could not set the music folder: {reply}")
        reply = session.send({"cmd": "command", "name": "RescanLibraryCommand"})
        if not reply.get("ok"):
            raise RuntimeError(f"Could not start the scan: {reply}")
        deadline = time.time() + 240
        while time.time() < deadline:
            state = session.send({"cmd": "state"})
            if not state.get("ok"):
                raise RuntimeError(f"State failed: {state}")
            if not state["page"]["isScanning"] and state["counts"]["tracks"] >= track_count:
                break
            time.sleep(0.1)
        else:
            raise RuntimeError("Timed out waiting for the fixture scan")
    finally:
        session.close()

    db_path = os.path.join(data_dir, "needle.db")
    conn = sqlite3.connect(db_path)
    try:
        paths = [row[0] for row in conn.execute("SELECT file_path FROM tracks ORDER BY file_path LIMIT 30")]
        conn.execute("DELETE FROM queue_items")
        for position, path in enumerate(paths):
            conn.execute("INSERT INTO queue_items (position, track_path) VALUES (?, ?)", (position, path))
        for key, value in (
            ("queue_index", "0"),
            ("queue_position", "0"),
            ("queue_manual", ""),
            ("normalize_volume", "0"),
            ("clean_metadata", "1"),
        ):
            conn.execute("INSERT OR REPLACE INTO settings (key, value) VALUES (?, ?)", (key, value))
        conn.commit()
    finally:
        conn.close()
    return db_path


def timed_startup(exe, template_db, work_root, tag, trace_path=None):
    data_dir = os.path.join(work_root, tag)
    if os.path.exists(data_dir):
        shutil.rmtree(data_dir)
    os.makedirs(data_dir)
    shutil.copy(template_db, os.path.join(data_dir, "needle.db"))
    start = time.perf_counter()
    env = dict(os.environ)
    if trace_path:
        env["NEEDLE_TRACE"] = trace_path
    proc = subprocess.Popen(
        [exe, "--harness", "--data-dir", data_dir],
        stdin=subprocess.PIPE,
        stdout=subprocess.PIPE,
        stderr=subprocess.DEVNULL,
        text=True,
        bufsize=1,
        env=env,
    )
    proc.stdin.write('{"cmd":"hello"}\n')
    proc.stdin.flush()
    line = proc.stdout.readline()
    elapsed = time.perf_counter() - start
    if not line or '"ok":true' not in line:
        proc.kill()
        raise RuntimeError(f"Startup failed: {line[:200]}")
    proc.stdin.write('{"cmd":"exit"}\n')
    proc.stdin.flush()
    try:
        proc.wait(timeout=20)
    except Exception:
        proc.kill()
    return elapsed * 1000.0


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--baseline", required=True)
    parser.add_argument("--optimized", required=True)
    parser.add_argument("--pairs", type=int, default=12)
    args = parser.parse_args()

    baseline = os.path.abspath(args.baseline)
    optimized = os.path.abspath(args.optimized)
    for exe in (baseline, optimized):
        if not os.path.isfile(exe):
            raise SystemExit(f"Missing executable: {exe}")

    root = tempfile.mkdtemp(prefix="needle-startup-bench-")
    try:
        library = os.path.join(root, "library")
        count = make_library(library)
        fixture_dir = os.path.join(root, "fixture")
        db = build_fixture_database(optimized, fixture_dir, library, count)
        runs_root = os.path.join(root, "runs")
        os.makedirs(runs_root)

        timed_startup(baseline, db, runs_root, "warm-a")
        timed_startup(optimized, db, runs_root, "warm-b")

        baseline_times = []
        optimized_times = []
        for pair in range(args.pairs):
            if pair % 2 == 0:
                a = timed_startup(baseline, db, runs_root, "a")
                b = timed_startup(optimized, db, runs_root, "b")
            else:
                b = timed_startup(optimized, db, runs_root, "b")
                a = timed_startup(baseline, db, runs_root, "a")
            baseline_times.append(a)
            optimized_times.append(b)
            print(f"pair {pair + 1}: baseline={a:.0f}ms optimized={b:.0f}ms ratio={b / a:.3f}", flush=True)

        med_a = statistics.median(baseline_times)
        med_b = statistics.median(optimized_times)
        ratio = med_b / med_a
        print()
        print(f"baseline  median={med_a:.0f}ms min={min(baseline_times):.0f}ms")
        print(f"optimized median={med_b:.0f}ms min={min(optimized_times):.0f}ms")
        print(f"reduction={100 * (1 - ratio):.1f}% speedup={1 / ratio:.2f}x")
        paired = statistics.median([b / a for a, b in zip(baseline_times, optimized_times)])
        print(f"paired median ratio={paired:.3f} reduction={100 * (1 - paired):.1f}%")
        trace_path = os.path.join(root, "trace.txt")
        timed_startup(optimized, db, runs_root, "traced", trace_path)
        print("--- optimized phase trace ---")
        print(open(trace_path, encoding="utf-8").read())
    finally:
        shutil.rmtree(root, ignore_errors=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
