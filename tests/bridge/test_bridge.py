import json
import os
import socket
import sys
import tempfile
import threading
import time
import unittest

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from fake_live import make  # noqa: E402
from tenant import Tenant, port_free  # noqa: E402


class BridgeTests(unittest.TestCase):
    def setUp(self):
        self.song, self.b = make()

    def call(self, tool, **a):
        out = {}
        t = threading.Thread(target=lambda: out.update(self.b._ask(tool, a, 5)))
        t.start()
        while t.is_alive():
            self.b.tick()
            self.song.settle()
            time.sleep(0.0005)
        return out

    def ok(self, tool, **a):
        r = self.call(tool, **a)
        self.assertTrue(r["ok"], r)
        self.assertEqual([], r["data"].get("mismatch", []))
        return r["data"]

    def undo(self, d):
        r = self.ok(d["undo"]["tool"], **d["undo"]["arguments"])
        self.assertEqual(d["digest_before"], r["digest_after"])

    def refused(self, tool, **a):
        before = self.call("read_clips", track_index=a.get("track_index"))["data"]["digest"]
        r = self.call(tool, **a)
        self.assertFalse(r["ok"])
        self.assertIs(False, r["applied"])
        self.assertEqual(before, self.call("read_clips", track_index=a.get("track_index"))["data"]["digest"])
        return r["error"]

    def spans(self, i):
        return [(c.start_time, c.end_time) for c in self.song.tracks[i].arrangement_clips]

    def test_copy_keeps_warp_and_pitch(self):
        d = self.ok("copy_arrangement_clip", track_index=1, arrangement_clip_index=0, destination_time=32, count=3, every=16, expected_start=16, expected_end=24, expected_track_name="Gitar")
        self.assertEqual([(16, 24), (32, 40), (48, 56), (64, 72)], self.spans(1))
        a, *rest = self.song.tracks[1].arrangement_clips
        for c in rest:
            self.assertEqual((11, 13), (c.pitch_coarse, len(c.warp_markers)))
            self.assertEqual([m.sample_time for m in a.warp_markers], [m.sample_time for m in c.warp_markers])
        self.song.settle()
        self.assertEqual(5.0, self.song.current_song_time)
        self.undo(d)
        self.assertEqual([(16, 24)], self.spans(1))

    def test_copy_refuses_overlap(self):
        self.refused("copy_arrangement_clip", track_index=0, arrangement_clip_index=0, destination_time=12)
        self.refused("copy_arrangement_clip", track_index=0, arrangement_clip_index=0, destination_time=4)
        self.refused("copy_arrangement_clip", track_index=0, arrangement_clip_index=0, destination_time=32, count=2, every=4)
        self.refused("copy_arrangement_clip", track_index=0, arrangement_clip_index=0, destination_time=4, overwrite=True)
        d = self.ok("copy_arrangement_clip", track_index=0, arrangement_clip_index=0, destination_time=8, overwrite=True)
        self.assertIsNone(d["undo"])

    def test_guards(self):
        self.refused("copy_arrangement_clip", track_index=0, arrangement_clip_index=0, destination_time=32, expected_start=8)
        self.refused("copy_arrangement_clip", track_index=0, arrangement_clip_index=0, destination_time=32, expected_track_name="Başka")
        self.refused("copy_arrangement_clip", track_index=0, arrangement_clip_index=7, destination_time=32)
        self.refused("copy_arrangement_clip", track_index=0, arrangement_clip_index=0, destination_time=float("nan"))
        self.refused("set_arrangement_clip", track_index=0, arrangement_clip_index=0, gain=0.5, expected={"gain": 0.9})
        self.song.record_mode = True
        self.refused("move_arrangement_clip", track_index=0, arrangement_clip_index=0, destination_time=32)
        self.song.record_mode, self.song.tracks[0].is_frozen = False, True
        self.refused("move_arrangement_clip", track_index=0, arrangement_clip_index=0, destination_time=32)

    def test_partial_failure_is_reported(self):
        self.song.fail_after = 1
        r = self.call("copy_arrangement_clip", track_index=0, arrangement_clip_index=0, destination_time=32, count=3)
        self.assertEqual((False, True), (r["ok"], r["applied"]))
        self.song.fail_after = 0
        r = self.call("copy_arrangement_clip", track_index=1, arrangement_clip_index=0, destination_time=32)
        self.assertEqual((False, False), (r["ok"], r["applied"]))

    def test_move(self):
        self.undo(self.ok("move_arrangement_clip", track_index=1, arrangement_clip_index=0, destination_time=64))
        d = self.ok("move_arrangement_clip", track_index=1, arrangement_clip_index=0, destination_time=17)
        self.assertEqual([(17, 25)], self.spans(1))
        self.undo(d)
        self.assertEqual([(16, 24)], self.spans(1))

    def test_failed_move_keeps_the_original(self):
        self.song.fail_after = 0
        self.call("move_arrangement_clip", track_index=1, arrangement_clip_index=0, destination_time=64)
        self.assertEqual([(16, 24)], self.spans(1))

    def test_settings(self):
        d = self.ok("set_arrangement_clip", track_index=1, arrangement_clip_index=0, muted=True, gain=0.6, pitch_coarse=12, loop_start=9, loop_end=12, name="Yeni", expected={"gain": 0.4})
        c = self.song.tracks[1].arrangement_clips[0]
        self.assertEqual((True, 0.6, 12, 9, 12, "Yeni"), (c.muted, c.gain, c.pitch_coarse, c.loop_start, c.loop_end, c.name))
        self.undo(d)
        self.refused("set_arrangement_clip", track_index=2, arrangement_clip_index=0, gain=0.5)
        self.refused("set_arrangement_clip", track_index=1, arrangement_clip_index=0)

    def test_notes(self):
        n = {"pitch": 40, "start_time": 0, "duration": 1}
        self.undo(self.ok("write_arrangement_notes", track_index=2, arrangement_clip_index=0, notes=[n]))
        d = self.ok("write_arrangement_notes", track_index=2, arrangement_clip_index=0, notes=[n], replace=True)
        self.assertEqual([40], [x.pitch for x in self.song.tracks[2].arrangement_clips[0].notes])
        self.undo(d)
        self.refused("write_arrangement_notes", track_index=2, arrangement_clip_index=0, notes=[n, {"pitch": 200, "start_time": 0, "duration": 1}], replace=True)
        self.refused("write_arrangement_notes", track_index=0, arrangement_clip_index=0, notes=[n])

    def test_warp(self):
        d = self.ok("edit_warp_markers", track_index=0, arrangement_clip_index=0, edits=[{"op": "add", "beat_time": 2}, {"op": "move", "beat_time": 2, "distance": 0.25}, {"op": "remove", "beat_time": 4}])
        self.assertEqual([(0, 0), (2.25, 1)], [(m["beat_time"], m["sample_time"]) for m in d["warp_markers"]])
        self.undo(d)
        self.refused("edit_warp_markers", track_index=0, arrangement_clip_index=0, edits=[{"op": "remove", "beat_time": 3}])
        self.refused("edit_warp_markers", track_index=2, arrangement_clip_index=0, edits=[{"op": "add", "beat_time": 3}])

    def test_create(self):
        d = self.ok("create_arrangement_clip", track_index=2, start_time=8, length=4, name="Dolgu", notes=[{"pitch": 36, "start_time": 0, "duration": 1}])
        self.assertEqual([(0, 8), (8, 12)], self.spans(2))
        self.undo(d)
        self.refused("create_arrangement_clip", track_index=2, start_time=4, length=8)
        self.refused("create_arrangement_clip", track_index=0, start_time=64, length=8)
        _, old = make(modern=False)
        self.assertNotIn("create_arrangement_clip", old.supported())
        self.assertIn("copy_arrangement_clip", old.supported())

    def test_locators(self):
        self.undo(self.ok("edit_locator", op="rename", time=0, name="Intro"))
        d = self.ok("edit_locator", op="delete", time=160)
        self.assertEqual(["Giriş"], [c.name for c in self.song.cue_points])
        self.assertEqual(5.0, self.song.current_song_time)
        self.undo(d)
        self.assertEqual(["Giriş", "Kapanış"], [c.name for c in self.song.cue_points])
        self.refused("edit_locator", op="delete", time=99)
        self.song.is_playing = True
        self.refused("edit_locator", op="delete", time=0)

    def test_read(self):
        d = self.call("read_clips", track_index=1)["data"]
        self.assertEqual((13, 11, 0), (d["clips"][0]["warp_marker_count"], d["clips"][0]["pitch_coarse"], d["clips"][0]["index"]))
        d = self.call("read_clips", track_index=2, arrangement_clip_index=0)["data"]
        self.assertEqual(36, d["clip"]["notes"][0]["pitch"])

    def test_unstarted_command_is_cancelled(self):
        r = self.b._ask("copy_arrangement_clip", {"track_index": 0, "arrangement_clip_index": 0, "destination_time": 32}, 0.01)
        self.assertIs(False, r["applied"])
        self.b.tick()
        self.assertEqual(2, len(self.spans(0)))

    def test_socket_needs_the_token(self):
        with tempfile.TemporaryDirectory() as d:
            f = os.path.join(d, "x", "bridge.json")
            song, b = make(state_file=f)
            b.start()
            with open(f) as h:
                info = json.load(h)
            self.assertEqual("127.0.0.1", b._server.getsockname()[0])

            def send(raw):
                with socket.create_connection(("127.0.0.1", info["port"]), 2) as s:
                    s.sendall(raw)
                    s.settimeout(2)
                    end = time.time() + 2
                    s.setblocking(False)
                    while time.time() < end:
                        b.tick()
                        try:
                            return s.recv(65536)
                        except BlockingIOError:
                            time.sleep(0.002)
                        except ConnectionError:
                            return b""

            ask = lambda token: json.dumps({"id": 1, "token": token, "tool": "hello"}).encode() + b"\n"
            self.assertEqual(b"", send(ask("yanlış")))
            self.assertEqual(b"", send(b"POST / HTTP/1.1\r\nHost: 127.0.0.1\r\n\r\n" + ask(info["token"])))
            self.assertEqual("1.0.0", json.loads(send(ask(info["token"])))["data"]["version"])
            b.stop()
            self.assertFalse(os.path.exists(f))


class Surface(object):
    def __init__(self, running=True):
        self.running, self.gone, self.drawn = running, 0, 0

    def update_display(self):
        self.drawn += 1

    def disconnect(self):
        self.gone += 1


class TenantTests(unittest.TestCase):
    def setUp(self):
        self.now, self.free, self.made, self.log = 0.0, True, [], []
        self.next = Surface

    def tenant(self):
        def make_one():
            self.made.append(self.next())
            return self.made[-1]
        return Tenant(make_one, lambda: self.free, self.log.append, lambda: self.now)

    def at(self, t, now):
        self.now = now
        t.tick()
        return len(self.made)

    def test_waits_then_starts_once(self):
        t = self.tenant()
        self.assertEqual([0, 0, 1, 1], [self.at(t, x) for x in (0, 1.4, 1.6, 60)])
        t.update()
        t.stop()
        self.assertEqual((1, 1), (self.made[0].drawn, self.made[0].gone))
        self.assertEqual(1, self.at(t, 120))

    def test_own_abletonmcp_row_is_left_alone(self):
        t = self.tenant()
        self.free = False
        self.assertEqual([0, 0], [self.at(t, x) for x in (2, 30)])
        t.update()
        self.free = True
        self.assertEqual(1, self.at(t, 40))

    def test_lost_race_is_cleaned_up_and_retried(self):
        t = self.tenant()
        self.next = lambda: Surface(False)
        self.assertEqual(1, self.at(t, 2))
        self.assertEqual((None, 1), (t.surface, self.made[0].gone))
        self.next = Surface
        self.assertEqual([1, 2], [self.at(t, x) for x in (3, 8)])

    def test_failure_does_not_repeat(self):
        t = self.tenant()

        def broken():
            raise RuntimeError("x")
        self.next = broken
        self.at(t, 2)
        self.at(t, 60)
        self.assertEqual(1, len(self.log))

    def test_port_check(self):
        s = socket.socket()
        s.bind(("127.0.0.1", 0))
        s.listen(1)
        port = s.getsockname()[1]
        self.assertFalse(port_free("127.0.0.1", port))
        s.close()
        self.assertTrue(port_free("127.0.0.1", port))


if __name__ == "__main__":
    unittest.main()
