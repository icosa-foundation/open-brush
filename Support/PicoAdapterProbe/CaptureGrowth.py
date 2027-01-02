"""Record the Unity Paper topology test. Use ANDROID_SERIAL for multiple devices."""
import argparse
from datetime import datetime
from pathlib import Path
import re
import subprocess
import time

parser = argparse.ArgumentParser()
parser.add_argument("--stock", action="store_true", help="Run the SyncMesh control")
parser.add_argument("--capture", action="store_true", help="Save spatial screenshots for inspection")
parser.add_argument("--resize", action="store_true", help="Start at the first frame and double on overflow")
parser.add_argument("--cycles", type=int, default=1, choices=range(1, 51), metavar="N",
                    help="Replay 1-50 times, resetting capacity for each stroke")
parser.add_argument("--offset", nargs=2, type=float, default=(0, 0), metavar=("X", "Y"),
                    help="Translate the probe within its volume in Unity units")
parser.add_argument("--inspect", action="store_true", help="Hold each allocation for inspection")
args = parser.parse_args()
package = "com.openbrush.unitymeshbench"
mode = "stock" if args.stock else "raw"
if args.resize:
    mode += "-resize"
out = Path(__file__).resolve().parents[2] / "Builds" / "PicoAdapterTrials" / datetime.now().strftime(f"paper-{mode}-%Y%m%d-%H%M%S")


def shell(*argv):
    return subprocess.check_output(["adb", "shell", *argv], timeout=8).decode(errors="replace").strip()


def events():
    text = shell("logcat", "-d", "-v", "epoch", f"--pid={pid}", "Unity:I", "OBAdapter:I", "libc:F", "AndroidRuntime:E", "'*:S'")
    (out / "events.log").write_text(text, encoding="utf-8")
    return text


def current():
    return shell(f"pidof {package} || true")


if current():
    raise SystemExit("Benchmark already running. Check ownership before restarting.")
out.mkdir(parents=True)
print(out, flush=True)
shell("input", "keyevent", "KEYCODE_WAKEUP")
shell("am", "start", "-n", f"{package}/com.unity3d.player.SpatialAdapterPlayerActivity",
      "--ez", "ob_raw", str(not args.stock).lower(), "--ez", "ob_growth", "true",
      "--ez", "ob_resize", str(args.resize).lower(), "--ei", "ob_cycles", str(args.cycles),
      "--ez", "ob_inspect", str(args.inspect).lower(), "--ef", "ob_x", str(args.offset[0]), "--ef", "ob_y", str(args.offset[1]))
deadline = time.monotonic() + 8
while not (pid := current()).isdigit():
    if time.monotonic() >= deadline:
        raise SystemExit("Launch failed")
    time.sleep(.15)
print(f"pid={pid}", flush=True)
deadline = time.monotonic() + 30 + 10 * args.cycles
shots = 0
with (out / "times.csv").open("w") as times:
    times.write("file,start,end\n")
    while time.monotonic() < deadline:
        log = events()
        if re.search(r"\[OBPaperGrowth\] (FAILED|DONE)|\[OBAdapter\] FAILED|Fatal signal|FATAL EXCEPTION", log):
            break
        if "[OBPaperGrowth] BEGIN" not in log:
            if current() != pid:
                raise SystemExit("Player exited during startup")
            if "mWakefulness=Asleep" in shell("dumpsys", "power"):
                shell("input", "keyevent", "KEYCODE_WAKEUP")
            time.sleep(.25)
        elif args.capture:
            # One connection avoids losing the half-second empty checkpoint to
            # ADB and logcat round trips. Use the headset clock for both logs.
            duration = 7 if "uvPhase=" in log or " held vertices=" in log else (15 if args.inspect else 6)
            burst = subprocess.run(["adb", "exec-out",
                f'end=$(($(date +%s)+{duration})); while [ "$(date +%s)" -lt "$end" ]; do '
                'if dumpsys power | grep -q mWakefulness=Asleep; then input keyevent KEYCODE_WAKEUP; fi; '
                'echo OBSTART$(date +%s.%3N); screencap --spatial --size 800x800 -j || sleep 0.2; '
                'echo OBEND$(date +%s.%3N); done'], stdout=subprocess.PIPE, timeout=duration + 6)
            for match in re.finditer(rb"OBSTART([\d.]+)\s+(.*?)OBEND([\d.]+)", burst.stdout, re.S):
                data = match[2]
                start, end = data.find(b"\xff\xd8"), data.rfind(b"\xff\xd9")
                if 0 <= start < end:
                    name = f"shot-{shots:03}.jpg"
                    (out / name).write_bytes(data[start:end+2])
                    times.write(f"{name},{float(match[1])},{float(match[3])}\n")
                    shots += 1
            args.capture = False
        else:
            if "mWakefulness=Asleep" in shell("dumpsys", "power"):
                shell("input", "keyevent", "KEYCODE_WAKEUP")
            time.sleep(.2)
log = events()
for line in log.splitlines():
    if "OBAdapter:" in line or ("OBPaperGrowth" in line and "step=" not in line) or "FAILED" in line:
        print(line[:180])
match = re.search(r"\[OBPaperGrowth\] BEGIN raw=(True|False) frames=(\d+) capacity=(\d+)/(\d+)", log)
if not match or match[1] != str(not args.stock):
    raise SystemExit("Requested mode did not start")
peak = int(match[2])
if f"resize={args.resize} cycles={args.cycles}" not in log:
    raise SystemExit("Wrong replay settings")
if " held vertices=" in log:
    if not args.inspect or args.stock or "DONE raw=True attributeUpdates=1" not in log:
        raise SystemExit("Incomplete attribute hold")
    print("Static geometry submitted once. Verify rendering separately.")
    raise SystemExit(0)
if "uvPhase=" in log:
    if args.stock or not args.inspect or args.resize or args.cycles != 1:
        raise SystemExit("Unexpected UV probe")
    if re.findall(r"uvPhase=(\d+)", log) != ["0", "1", "2", "3", "0"] or "DONE raw=True uvUpdates=5" not in log:
        raise SystemExit("Incomplete UV sequence")
    print("Five UV submissions completed. Verify the captured displacements separately.")
    raise SystemExit(0)
generations = re.findall(r"generation=(\d+) step=(\d+) capacity=(\d+)/(\d+)", log)
expected = [(1, 1, int(match[3]), int(match[4]))]
if args.resize:
    # Known OBM3 Paper fixture: 24 vertices in frame 1, 12 more every two frames.
    if (peak, int(match[3]), int(match[4])) != (94, 576, 576):
        raise SystemExit("Unexpected growth fixture")
    expected = [(1, 1, 24, 24), (2, 2, 48, 48), (3, 6, 96, 96),
                (4, 14, 192, 192), (5, 30, 384, 384), (6, 62, 768, 768)]
if [tuple(map(int, g)) for g in generations] != expected * args.cycles:
    raise SystemExit(f"Unexpected allocations. Inspect {out / 'events.log'}")
if not args.stock:
    binds = re.findall(r"Verified attached buffer uid=(\d+) vertices=(\d+) indices=(\d+)", log)
    if len({b[0] for b in binds}) != 1 or [(int(v), int(i)) for _, v, i in binds] != [
            (v, i) for _, _, v, i in expected] * args.cycles:
        raise SystemExit("Expected new resources on one stable entity")
    if log.count(f"binds={len(expected)} writes={3*peak-len(expected)} ") != args.cycles:
        raise SystemExit("Wrong callback totals")
for step, active in [(peak, peak), (peak*2, 0), (peak*3, peak)]:
    if log.count(f"step={step} active={active} indices={match[4] if active else 0}") != args.cycles:
        raise SystemExit(f"Missing checkpoint {step}")
if f"[OBPaperGrowth] DONE raw={match[1]} updates={3*peak*args.cycles}" not in log:
    raise SystemExit("Incomplete playback")
print(f"Playback complete. {shots} screenshots saved. Inspect separately for rendering errors.")
