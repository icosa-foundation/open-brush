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
args = parser.parse_args()
package = "com.openbrush.unitymeshbench"
mode = "stock" if args.stock else "raw"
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
      "--ez", "ob_raw", str(not args.stock).lower(), "--ez", "ob_growth", "true")
deadline = time.monotonic() + 8
while not (pid := current()).isdigit():
    if time.monotonic() >= deadline:
        raise SystemExit("Launch failed")
    time.sleep(.15)
print(f"pid={pid}", flush=True)
deadline = time.monotonic() + 30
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
            burst = subprocess.run(["adb", "exec-out",
                'end=$(($(date +%s)+6)); while [ "$(date +%s)" -lt "$end" ]; do '
                'echo OBSTART$(date +%s.%3N); screencap --spatial --size 800x800 -j || sleep 0.2; '
                'echo OBEND$(date +%s.%3N); done'], stdout=subprocess.PIPE, timeout=12)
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
            time.sleep(.2)
log = events()
for line in log.splitlines():
    if "OBPaperGrowth" in line or "OBAdapter:" in line:
        print(line[:180])
match = re.search(r"\[OBPaperGrowth\] BEGIN raw=(True|False) frames=(\d+) capacity=(\d+)/(\d+)", log)
if not match or match[1] != str(not args.stock):
    raise SystemExit("Requested mode did not start")
peak = int(match[2])
if not args.stock and log.count("Verified attached buffer uid=") != 1:
    raise SystemExit("Expected a single native bind")
for step, active in [(peak, peak), (peak*2, 0), (peak*3, peak)]:
    if f"step={step} active={active} indices={match[4] if active else 0}" not in log:
        raise SystemExit(f"Missing checkpoint {step}")
if f"[OBPaperGrowth] DONE raw={match[1]} updates={3*peak}" not in log:
    raise SystemExit("Incomplete playback")
print(f"Playback complete. {shots} screenshots saved. Inspect separately for rendering errors.")
