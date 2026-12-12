"""Local inference worker. stdout is JSONL; libraries/logging go to stderr.

The source is read-only. Atomic checkpoints are per capture, independent of human
review decisions. Pause is acknowledged between bounded decode/inference operations.
"""
import contextlib
import hashlib
import io
import json
import os
from pathlib import Path
import sys
import threading
import time

PROFILE = "redwood-yolo26x-1280-2fps-jpeg95-v1"
WEIGHTS = {
    "redwood": ("md_v1000.0.0-redwood.pt", "acd98883074f7ea31d5c69ff0492e723f55f83bed8baa7dd3e248e11a6d0e545"),
    "yolo": ("yolo26x.pt", "9fdd44a31c504547ffb81d2c6d9e6dac3493c8eaa8b0398d3f43bae6c7003e92"),
}
protocol = sys.stdout
sys.stdout = sys.stderr
send_lock = threading.Lock()
gate = threading.Event()
gate.set()
paused_ack = False


def send(kind, message=None, identity=None, completed=0, total=0, work_done=None, work_total=None):
    with send_lock:
        protocol.write(json.dumps(dict(type=kind, message=message, identity=identity,
                                       completed=completed, total=total,
                                       workDone=work_done, workTotal=work_total)) + "\n")
        protocol.flush()


def commands():
    pending = b""
    while True:
        available = 4096
        if os.name == "nt":
            # Blocking CRT reads can deadlock NumPy/OpenBLAS DLL initialization on
            # Windows. Peek first and only read bytes already in the pipe.
            import ctypes
            import msvcrt
            count = ctypes.c_ulong()
            handle = ctypes.c_void_p(msvcrt.get_osfhandle(0))
            if not ctypes.windll.kernel32.PeekNamedPipe(handle, None, 0, None, ctypes.byref(count), None):
                break
            if not count.value:
                time.sleep(.02)
                continue
            available = min(available, count.value)
        data = os.read(0, available)
        if not data:
            break
        pending += data
        while b"\n" in pending:
            line, pending = pending.split(b"\n", 1)
            if line.strip() == b"pause":
                gate.clear()
            elif line.strip() == b"resume":
                gate.set()
    # The parent disappearing must not leave a GPU job running unattended.
    os._exit(0)


def checkpoint():
    global paused_ack
    if not gate.is_set():
        if not paused_ack:
            send("paused", "Paused — ready to review")
            paused_ack = True
        gate.wait()
    if paused_ack:
        send("status", "Analysis resumed")
        paused_ack = False


def digest(path):
    sha = hashlib.sha256()
    with open(path, "rb") as stream:
        while True:
            checkpoint()
            block = stream.read(1024 * 1024)
            if not block:
                return sha.hexdigest()
            sha.update(block)


def key(identity):
    return hashlib.sha256(identity.encode()).hexdigest()


def atomic_json(path, data):
    temp = path.with_suffix(".tmp")
    with open(temp, "w", encoding="utf-8") as stream:
        json.dump(data, stream, allow_nan=False)
        stream.flush()
        os.fsync(stream.fileno())
    os.replace(temp, path)


def lock_job(output):
    """Prevent two app instances writing the same capture checkpoints."""
    lock = open(output / ".job.lock", "a+b")
    if lock.tell() == 0:
        lock.write(b"0")
        lock.flush()
    lock.seek(0)
    try:
        if os.name == "nt":
            import msvcrt
            msvcrt.locking(lock.fileno(), msvcrt.LK_NBLCK, 1)
        else:
            import fcntl
            fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
    except OSError:
        lock.close()
        raise RuntimeError("Another app instance is already analysing this folder")
    return lock


def unchanged(item):
    stat = Path(item["path"]).stat()
    ticks = stat.st_mtime_ns // 100 + 621355968000000000
    if stat.st_size != item["length"] or ticks != item["modifiedTicks"]:
        raise RuntimeError("Source changed since folder scan. Reopen the folder before analysing.")


def sample_indices(fps, count):
    if not 0 < fps <= 1000 or count <= 0:
        raise RuntimeError("Video timing metadata is invalid")
    targets = set(round(t * fps / 2) for t in range(int(count / fps * 2) + 1))
    targets.add(count - 1)
    return {i for i in targets if 0 <= i < count}


def estimate_work(items, output):
    """Read video headers, not full clips. Reuse known frame counts on resume."""
    import cv2
    weights = []
    videos = sum(item["isVideo"] for item in items)
    checked = 0
    for item in items:
        checkpoint()
        if not item["isVideo"]:
            weights.append(1)
            continue
        checked += 1
        if checked == 1 or checked % 25 == 0 or checked == videos:
            send("estimating", f"Estimating work — video durations {checked:,} / {videos:,}")
        try:
            old = json.loads((output / key(item["identity"]) / "result.json").read_text(encoding="utf-8"))
            if old.get("profile") == PROFILE and old.get("identity") == item["identity"] and not old.get("error") and old.get("frames"):
                weights.append(len(old["frames"]))
                continue
        except (OSError, ValueError):
            pass
        cap = cv2.VideoCapture(item["path"])
        try:
            weights.append(len(sample_indices(cap.get(cv2.CAP_PROP_FPS), int(cap.get(cv2.CAP_PROP_FRAME_COUNT)))))
        except (RuntimeError, ValueError, OverflowError):
            # Unreadable clips still get an attempt and a visible failure result.
            weights.append(1)
        finally:
            cap.release()
    return weights


class WorkProgress:
    def __init__(self, weights):
        self.weights = weights
        self.total = sum(weights)
        self.done = 0
        self.current = 0
        self.index = 0

    def frame(self):
        self.current = min(self.current + 1, self.weights[self.index])
        send("progress", completed=self.index, total=len(self.weights),
             work_done=self.done + self.current, work_total=self.total)

    def finish_capture(self):
        # Cached and failed captures both settle their allocation. Failures are
        # reported separately; 100% means the job finished, not that every file succeeded.
        self.done += self.weights[self.index]
        self.current = 0
        self.index += 1


def frames(item):
    import cv2
    from PIL import Image, ImageOps
    if not item["isVideo"]:
        checkpoint()
        with Image.open(item["path"]) as src:
            yield 0, 0, ImageOps.exif_transpose(src).convert("RGB")
        return
    cap = cv2.VideoCapture(item["path"])
    try:
        fps = cap.get(cv2.CAP_PROP_FPS)
        count = int(cap.get(cv2.CAP_PROP_FRAME_COUNT))
        if not cap.isOpened() or not 0 < fps <= 1000 or count <= 0:
            raise RuntimeError("Video could not be opened or timing metadata is invalid")
        targets = sample_indices(fps, count)
        index = 0
        while True:
            checkpoint()
            if not cap.grab():
                break
            if index in targets:
                ok, frame = cap.retrieve()
                if not ok:
                    raise RuntimeError("Video frame decode failed")
                # Match the evaluated JPEG95 video preprocessing exactly.
                ok, encoded = cv2.imencode(".jpg", frame, [cv2.IMWRITE_JPEG_QUALITY, 95])
                if not ok:
                    raise RuntimeError("Video frame conversion failed")
                with Image.open(io.BytesIO(encoded.tobytes())) as src:
                    yield index, round(index / fps, 4), src.convert("RGB")
            index += 1
        if index < count - 2:
            raise RuntimeError("Video decode ended before expected final frame")
    finally:
        cap.release()


class Detectors:
    def __init__(self, models, output):
        os.environ["YOLO_OFFLINE"] = "true"
        os.environ["YOLO_AUTOINSTALL"] = "false"
        (output / "settings" / "Ultralytics").mkdir(parents=True, exist_ok=True)
        os.environ["YOLO_CONFIG_DIR"] = str(output / "settings")
        for name, sha in WEIGHTS.values():
            checkpoint()
            if digest(models / name) != sha:
                raise RuntimeError(f"Model checksum mismatch: {name}")
        import torch
        from megadetector.detection import run_detector
        from ultralytics import YOLO, settings
        settings.update({"sync": False})
        torch.set_num_threads(4)
        self.device = 0 if torch.cuda.is_available() else "cpu"
        send("status", "Loading Redwood and YOLO26x on " + (torch.cuda.get_device_name(0) if self.device == 0 else "CPU (slower)"))
        checkpoint()
        self.redwood = run_detector.load_detector(str(models / WEIGHTS["redwood"][0]))
        checkpoint()
        self.yolo = YOLO(str(models / WEIGHTS["yolo"][0]))

    def predict(self, image):
        checkpoint()
        r = self.redwood.generate_detections_one_image(image, image_id="local-analysis",
            detection_threshold=.01, image_size=1280, augment=False)
        if r.get("failure"):
            raise RuntimeError(r["failure"])
        redwood = []
        w, h = image.size
        for d in r["detections"]:
            x, y, bw, bh = d["bbox"]
            cls = int(d["category"]) - 1
            redwood.append(dict(xyxy=[x*w, y*h, (x+bw)*w, (y+bh)*h], score=d["conf"],
                                classId=cls, label=["animal", "person", "vehicle"][cls]))
        checkpoint()
        r = self.yolo.predict(source=image, imgsz=1280, conf=.01, iou=.5,
                              device=self.device, verbose=False, save=False)[0]
        classes = {0: 1, **{c: 0 for c in range(14, 24)}}
        yolo = [dict(xyxy=xy, score=float(conf), classId=classes[int(cls)], label=r.names[int(cls)])
                for xy, conf, cls in zip(r.boxes.xyxy.cpu().tolist(), r.boxes.conf.cpu().tolist(), r.boxes.cls.cpu().tolist())
                if int(cls) in classes]
        return redwood, yolo


def analyse(item, detectors, directory, sha, progress=None):
    result = dict(profile=PROFILE, identity=item["identity"], sha256=sha, frames=[], error=None)
    # Retain at most eight screen-sized previews per capture, not every video frame.
    previews = {}
    try:
        for index, timestamp, image in frames(item):
            redwood, yolo = detectors.predict(image)
            frame = dict(index=index, time=timestamp, width=image.width, height=image.height,
                         redwood=redwood, yolo=yolo, preview=None)
            result["frames"].append(frame)
            score = max([b["score"] / threshold for boxes, threshold in [(redwood, .3), (yolo, .25)]
                         for b in boxes if b["classId"] < 2] or [0])
            # Always retain the first frame; the remaining seven prioritise strongest detections.
            rank = float("inf") if len(result["frames"]) == 1 else score
            if len(previews) < 8 or rank > min(p[0] for p in previews.values()):
                thumb = image.copy()
                thumb.thumbnail((1280, 900))
                encoded = io.BytesIO()
                thumb.save(encoded, format="JPEG", quality=85)
                previews[index] = (rank, encoded.getvalue(), frame)
                if len(previews) > 8:
                    del previews[min(previews, key=lambda i: previews[i][0])]
            image.close()
            if progress is not None:
                progress.frame()
        if not result["frames"]:
            raise RuntimeError("No frames decoded")
        unchanged(item)
        if digest(item["path"]) != sha:
            raise RuntimeError("Source changed during analysis")
        for index, (_, jpeg, frame) in previews.items():
            name = f"frame-{index}.jpg"
            temp = directory / (name + ".tmp")
            temp.write_bytes(jpeg)
            os.replace(temp, directory / name)
            frame["preview"] = name
    except Exception as exc:
        result["error"] = str(exc)
    return result


def main():
    job = json.loads(Path(sys.argv[1]).read_text(encoding="utf-8-sig"))
    if job["profile"] != PROFILE:
        raise RuntimeError("App and worker analysis profiles differ")
    threading.Thread(target=commands, daemon=True).start()
    output = Path(job["output"])
    job_lock = lock_job(output)  # Keep open until the worker exits; OS releases on crash.
    detectors = None
    total = len(job["items"])
    send("estimating", "Estimating work from video durations…")
    progress = WorkProgress(estimate_work(job["items"], output))
    send("progress", completed=0, total=total, work_done=0, work_total=progress.total)
    for completed, item in enumerate(job["items"], 1):
        checkpoint()
        directory = output / key(item["identity"])
        directory.mkdir(parents=True, exist_ok=True)
        result_path = directory / "result.json"
        send("status", f"Analysing {completed:,} / {total:,} — {Path(item['path']).name}", completed=completed-1, total=total)
        try:
            unchanged(item)
            sha = digest(item["path"])
            try:
                old = json.loads(result_path.read_text(encoding="utf-8"))
            except (OSError, ValueError):
                old = {}
            if old.get("profile") == PROFILE and old.get("identity") == item["identity"] and old.get("sha256") == sha and not old.get("error") and old.get("frames"):
                progress.finish_capture()
                send("result", identity=item["identity"], completed=completed, total=total,
                     work_done=progress.done, work_total=progress.total)
                continue
            if detectors is None:
                send("status", "Preparing local models…", completed=completed-1, total=total)
                # Setup failures stop the job, rather than stamping every capture as failed.
                detectors = Detectors(Path(job["modelsDirectory"]), output)
            result = analyse(item, detectors, directory, sha, progress)
        except (FileNotFoundError, PermissionError) as exc:
            # Missing runtime/weights is fatal; a removed or inaccessible source can be retried.
            if not Path(item["path"]).exists():
                result = dict(profile=PROFILE, identity=item["identity"], sha256="", frames=[], error=str(exc))
            else:
                raise
        except RuntimeError as exc:
            if detectors is None and "Source changed" not in str(exc):
                raise
            result = dict(profile=PROFILE, identity=item["identity"], sha256="", frames=[], error=str(exc))
        atomic_json(result_path, result)
        progress.finish_capture()
        send("result", identity=item["identity"], completed=completed, total=total,
             work_done=progress.done, work_total=progress.total)
    send("finished", "Analysis complete — results saved", completed=total, total=total,
         work_done=progress.done, work_total=progress.total)


if __name__ == "__main__":
    try:
        main()
    except Exception as exc:
        send("error", str(exc))
        raise
