"""Run with the configured analysis Python: python tests/analysis_worker_checks.py.

No weights are needed. The subprocess regression exercises native imports while
the actual command reader is active, including pause acknowledgement and EOF exit.
"""
import json
import importlib.util
import pathlib
import queue
import subprocess
import sys
import threading
import tempfile
import unittest

WORKER = pathlib.Path(__file__).resolve().parents[1] / "src/Tullivo.Prototype/Analysis/worker.py"


class WorkerProtocolChecks(unittest.TestCase):
    def load_worker(self):
        original_stdout = sys.stdout
        try:
            spec = importlib.util.spec_from_file_location("analysis_progress_check", WORKER)
            worker = importlib.util.module_from_spec(spec)
            spec.loader.exec_module(worker)
            return worker
        finally:
            sys.stdout = original_stdout

    def test_progress_weights_real_video_and_updates_each_sample(self):
        import cv2
        import numpy as np
        from PIL import Image
        worker = self.load_worker()
        events = []
        worker.send = lambda kind, *args, **kwargs: events.append((kind, kwargs))
        with tempfile.TemporaryDirectory() as directory:
            root = pathlib.Path(directory)
            video = root / "ten-seconds.avi"
            writer = cv2.VideoWriter(str(video), cv2.VideoWriter_fourcc(*"MJPG"), 4, (64, 48))
            self.assertTrue(writer.isOpened())
            for _ in range(40):
                writer.write(np.zeros((48, 64, 3), dtype=np.uint8))
            writer.release()
            photo = root / "photo.jpg"
            Image.new("RGB", (64, 48)).save(photo)
            def item(path, is_video):
                stat = path.stat()
                return dict(path=str(path), identity=path.name, length=stat.st_size,
                            modifiedTicks=stat.st_mtime_ns // 100 + 621355968000000000, isVideo=is_video)
            items = [item(photo, False), item(video, True)]
            weights = worker.estimate_work(items, root)
            self.assertEqual(weights, [1, 21])
            progress = worker.WorkProgress(weights)
            class Detectors:
                def predict(self, image):
                    return [], []
            for media in items:
                result = worker.analyse(media, Detectors(), root, worker.digest(media["path"]), progress)
                self.assertIsNone(result["error"])
                progress.finish_capture()
            updates = [event for kind, event in events if kind == "progress"]
            self.assertEqual([event["work_done"] for event in updates], list(range(1, 23)))
            self.assertTrue(all(event["work_total"] == 22 for event in updates))
            self.assertAlmostEqual(updates[0]["work_done"] / updates[0]["work_total"] * 100, 4.54545, places=4)
            self.assertEqual(progress.done, 22)

    def test_progress_cached_failed_and_short_clips(self):
        worker = self.load_worker()
        self.assertEqual(len(worker.sample_indices(30, 300)), 21)
        self.assertEqual(len(worker.sample_indices(30, 600)), 41)
        self.assertEqual(worker.sample_indices(30, 1), {0})
        self.assertEqual(worker.sample_indices(1, 5), {0, 1, 2, 3, 4})
        progress = worker.WorkProgress([21, 1, 41])
        progress.finish_capture()  # A reused cache settles all of its sample work.
        self.assertEqual(progress.done, 21)
        progress.finish_capture()  # A failed capture is attempted, not silently pending forever.
        self.assertEqual(progress.done, 22)
        with tempfile.TemporaryDirectory() as directory:
            root = pathlib.Path(directory)
            media = dict(path=str(root / "unavailable.mp4"), identity="cached-video", isVideo=True)
            cached = root / worker.key(media["identity"])
            cached.mkdir()
            worker.atomic_json(cached / "result.json", dict(profile=worker.PROFILE, identity=media["identity"], error=None, frames=[{}] * 41))
            worker.send = lambda *args, **kwargs: None
            self.assertEqual(worker.estimate_work([media], root), [41])

    def test_only_one_worker_can_write_a_folder(self):
        original_stdout = sys.stdout
        try:
            spec = importlib.util.spec_from_file_location("analysis_worker_check", WORKER)
            worker = importlib.util.module_from_spec(spec)
            spec.loader.exec_module(worker)
        finally:
            sys.stdout = original_stdout
        with tempfile.TemporaryDirectory() as directory:
            folder = pathlib.Path(directory)
            lock = worker.lock_job(folder)
            try:
                with self.assertRaisesRegex(RuntimeError, "Another app instance"):
                    worker.lock_job(folder)
            finally:
                lock.close()
            worker.lock_job(folder).close()

    def test_native_import_pause_resume_and_parent_disconnect(self):
        code = f"""
import importlib.util,threading,time
spec=importlib.util.spec_from_file_location('analysis_worker',{str(WORKER)!r})
w=importlib.util.module_from_spec(spec);spec.loader.exec_module(w)
threading.Thread(target=w.commands,daemon=True).start()
import torch
w.send('ready')
while True:
    w.checkpoint()
    time.sleep(.02)
"""
        process = subprocess.Popen([sys.executable, "-u", "-c", code], stdin=subprocess.PIPE,
                                   stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True)
        messages = queue.Queue()
        def read():
            for line in process.stdout:
                messages.put(json.loads(line))
        threading.Thread(target=read, daemon=True).start()
        try:
            self.assertEqual(messages.get(timeout=15)["type"], "ready", "Native imports must finish while stdin is open")
            process.stdin.write("pause\n"); process.stdin.flush()
            self.assertEqual(messages.get(timeout=3)["type"], "paused")
            process.stdin.write("resume\n"); process.stdin.flush()
            self.assertEqual(messages.get(timeout=3)["message"], "Analysis resumed")
            process.stdin.close()
            self.assertEqual(process.wait(timeout=5), 0, "Worker must exit when the parent disconnects")
        finally:
            if process.poll() is None:
                if sys.platform == "win32":
                    subprocess.run(["taskkill", "/PID", str(process.pid), "/T", "/F"], capture_output=True)
                else:
                    process.kill()
                process.wait(timeout=5)
            process.stdout.close(); process.stderr.close()


if __name__ == "__main__":
    unittest.main()
