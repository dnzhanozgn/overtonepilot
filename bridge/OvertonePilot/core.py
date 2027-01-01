"""Köprünün Live'dan bağımsız kısmı. Live 11 Python 3.7 kullandığı için yalnız o sürümün sözdizimiyle yazılmıştır.

Her yazma, işlemden önceki ve sonraki özeti ve kendi tersini döndürür. Pilot geri alırken bu özetleri karşılaştırır;
kullanıcı arada bir şey değiştirdiyse dokunmaz.
"""
import hashlib
import hmac
import inspect
import json
import math
import os
import secrets
import socket
import threading
from collections import deque

VERSION = "1.0.0"
LIMIT = 1576800.0
EPS = 1e-3
MAX_LINE = 4 * 1024 * 1024
NOTE_FIELDS = ("pitch", "start_time", "duration", "velocity", "mute", "probability", "velocity_deviation", "release_velocity")
AUDIO = ("gain", "pitch_coarse", "pitch_fine", "warping", "warp_mode")
COMMON = ("name", "color_index", "muted", "looping", "loop_start", "loop_end", "start_marker", "end_marker")
SETTABLE = COMMON + AUDIO


class Problem(Exception):
    """İstek yapılamaz. Hiçbir şey yazılmadan önce atılır."""


def default_state_file():
    root = os.environ.get("LOCALAPPDATA") or os.path.expanduser("~")
    return os.path.join(root, "BeyondIQ Labs", "Overtone Pilot", "bridge.json")


def peek(o, key):
    try:
        return getattr(o, key)
    except Exception:
        return None


def number(v, what, low=0.0, high=LIMIT):
    if isinstance(v, bool) or not isinstance(v, (int, float)) or not math.isfinite(v) or not low <= v <= high:
        raise Problem("%s geçersiz" % what)
    return float(v)


def index(v, count, what):
    if isinstance(v, bool) or not isinstance(v, (int, float)) or v != int(v) or not 0 <= v < count:
        raise Problem("%s yok" % what)
    return int(v)


def same(a, b):
    if isinstance(a, bool) or isinstance(b, bool) or not isinstance(a, (int, float)) or not isinstance(b, (int, float)):
        return a == b
    return abs(a - b) <= EPS


def tidy(v):
    return round(float(v), 5) if isinstance(v, float) else v


class Bridge(object):
    READS = ("read_clips",)
    WRITES = ("copy_arrangement_clip", "move_arrangement_clip", "set_arrangement_clip", "write_arrangement_notes",
              "edit_warp_markers", "create_arrangement_clip", "edit_locator", "remove_arrangement_clips")

    PLACES = ("copy_arrangement_clip", "move_arrangement_clip", "create_arrangement_clip")

    def __init__(self, song, live, live_version, log, state_file=None):
        self._song, self._live, self._version, self._log = song, live, live_version, log
        self._file = state_file or default_state_file()
        self._token = secrets.token_hex(32)
        self._queue, self._lock = deque(), threading.Lock()
        self._running, self._busy, self._active = False, False, None
        self._server, self._clients = None, set()

    # -- okuma --------------------------------------------------------------------------------------------------

    def _track(self, a):
        tracks = list(self._song().tracks)
        t = tracks[index(a.get("track_index"), len(tracks), "Kanal")]
        want = a.get("expected_track_name")
        if want is not None and t.name != want:
            raise Problem("Kanal artık aynı değil")
        return t

    def _clip(self, a, track):
        if a.get("arrangement_clip_index") is not None:
            clips = list(track.arrangement_clips)
            c = clips[index(a["arrangement_clip_index"], len(clips), "Arrangement klibi")]
            for key, now in (("expected_start", c.start_time), ("expected_end", c.end_time)):
                if a.get(key) is not None and not same(a[key], now):
                    raise Problem("Klip artık orada değil")
            return c
        slots = list(track.clip_slots)
        slot = slots[index(a.get("clip_index"), len(slots), "Klip yuvası")]
        if not slot.has_clip:
            raise Problem("Yuva boş")
        return slot.clip

    @staticmethod
    def _notes(clip):
        read = peek(clip, "get_all_notes_extended")
        notes = read() if callable(read) else clip.get_notes_extended(0, 128, -(2 ** 14), 2 ** 15)
        out = [dict((k, tidy(peek(n, k))) for k in NOTE_FIELDS if peek(n, k) is not None) for n in notes]
        return sorted(out, key=lambda n: (n["start_time"], n["pitch"]))

    @staticmethod
    def _markers(clip):
        if not peek(clip, "warping"):
            return []
        return [{"beat_time": tidy(w.beat_time), "sample_time": tidy(w.sample_time)} for w in peek(clip, "warp_markers") or []]

    def _describe(self, clip):
        d = {"name": clip.name, "start_time": tidy(clip.start_time), "end_time": tidy(clip.end_time), "is_midi_clip": bool(clip.is_midi_clip)}
        for k in COMMON[1:] + (() if clip.is_midi_clip else AUDIO):
            d[k] = tidy(peek(clip, k))
        if clip.is_midi_clip:
            d["notes"] = self._notes(clip)
        else:
            d["warp_markers"] = self._markers(clip)
        return d

    def _state(self, a):
        """Komutun dokunabileceği her şey: kanalın klipleri, kanal yoksa locator'lar."""
        if a.get("track_index") is None:
            return {"locators": [{"name": c.name, "time": tidy(c.time)} for c in sorted(self._song().cue_points, key=lambda c: c.time)]}
        t = self._track({"track_index": a["track_index"]})
        return {"clips": [self._describe(c) for c in t.arrangement_clips],
                "session": [[i, self._describe(s.clip)] for i, s in enumerate(t.clip_slots) if s.has_clip]}

    @staticmethod
    def _digest(state):
        return hashlib.sha256(json.dumps(state, sort_keys=True).encode("utf-8")).hexdigest()

    def read_clips(self, a):
        state = self._state(a)
        out = {"digest": self._digest(state)}
        if "locators" in state:
            out.update(state)
            return out
        if a.get("arrangement_clip_index") is None and a.get("clip_index") is None:
            brief = []
            for i, c in enumerate(state["clips"]):
                c["index"] = i
                c["note_count" if c["is_midi_clip"] else "warp_marker_count"] = len(c.pop("notes" if c["is_midi_clip"] else "warp_markers"))
                brief.append(c)
            out["clips"] = brief
            return out
        clip = self._clip(a, self._track(a))
        out["clip"] = self._describe(clip)
        if not clip.is_midi_clip:
            out["clip"]["gain_display"] = peek(clip, "gain_display_string")
        return out

    # -- yazma --------------------------------------------------------------------------------------------------

    def _writable(self, a):
        t = self._track(a)
        if peek(t, "is_frozen"):
            raise Problem("Kanal dondurulmuş")
        if self._song().record_mode:
            raise Problem("Kayıt sürüyor")
        return t

    @staticmethod
    def _at(track, start, end=None):
        for i, c in enumerate(track.arrangement_clips):
            if abs(c.start_time - start) < EPS and (end is None or abs(c.end_time - end) < EPS):
                return i, c
        return None, None

    @staticmethod
    def _hits(track, start, end, skip=()):
        return [c for c in track.arrangement_clips if c.start_time < end - EPS and c.end_time > start + EPS
                and not any(abs(c.start_time - s) < EPS and abs(c.end_time - e) < EPS for s, e in skip)]

    def copy_arrangement_clip(self, a):
        t = self._writable(a)
        c = self._clip(a, t)
        start, end = c.start_time, c.end_time
        length = end - start
        count = int(number(a.get("count") or 1, "Tekrar sayısı", 1, 128))
        every = number(a.get("every") or length, "Aralık", EPS)
        first = number(a.get("destination_time"), "Hedef")
        if every < length - EPS:
            raise Problem("Kopyalar birbirinin üstüne biner")
        places = [first + i * every for i in range(count)]
        if places[-1] + length > LIMIT:
            raise Problem("Hedef Arrangement'ın dışında")
        if any(p < end - EPS and p + length > start + EPS for p in places):
            raise Problem("Kopya klibin kendi üstüne biner")
        hits = [h for p in places for h in self._hits(t, p, p + length)]
        if hits and not a.get("overwrite"):
            raise Problem("Hedef aralıkta klip var")
        for p in places:
            t.duplicate_clip_to_arrangement(c, p)
        missing = [p for p in places if self._at(t, p, p + length)[1] is None]
        undo = None if hits or missing else {"tool": "remove_arrangement_clips", "arguments": {"ranges": [[p, p + length] for p in places]}}
        return {"placed": len(places) - len(missing), "mismatch": ["%d kopya yerinde yok" % len(missing)] if missing else []}, undo

    def move_arrangement_clip(self, a):
        t = self._writable(a)
        c = self._clip(a, t)
        start, end = c.start_time, c.end_time
        length, to = end - start, number(a.get("destination_time"), "Hedef")
        if to + length > LIMIT:
            raise Problem("Hedef Arrangement'ın dışında")
        if abs(to - start) < EPS:
            raise Problem("Klip zaten orada")
        hits = self._hits(t, to, to + length, [(start, end)])
        if hits and not a.get("overwrite"):
            raise Problem("Hedef aralıkta klip var")

        def place(source, at):
            t.duplicate_clip_to_arrangement(source, at)
            made = self._at(t, at, at + length)[1]
            if made is None:
                raise RuntimeError("Kopya yerinde yok, asıl klip silinmedi")
            return made

        if to < end - EPS and to + length > start + EPS:
            # Hedef klibin kendi yerine biniyor: Live üst üste gelen kısmı kırpacağı için önce boş bir yere alınır.
            last = max([to + length, float(peek(self._song(), "last_event_time") or 0)] + [x.end_time for x in t.arrangement_clips])
            parked = place(c, math.ceil(last / 4.0) * 4.0 + 16.0)
            t.delete_clip(c)
            place(parked, to)
            t.delete_clip(parked)
        else:
            place(c, to)
            t.delete_clip(self._at(t, start, end)[1])
        i = self._at(t, to, to + length)[0]
        return {"mismatch": []}, None if hits else {"tool": "move_arrangement_clip", "arguments": {
            "arrangement_clip_index": i, "destination_time": start, "expected_start": to, "expected_end": to + length}}

    def set_arrangement_clip(self, a):
        t = self._writable(a)
        c = self._clip(a, t)
        want = dict((k, a[k]) for k in SETTABLE if a.get(k) is not None)
        if not want:
            raise Problem("Değişecek ayar yok")
        if c.is_midi_clip and any(k in AUDIO for k in want):
            raise Problem("Bu ayar yalnız ses klibinde var")
        old = dict((k, tidy(peek(c, k))) for k in want)
        for k, v in (a.get("expected") or {}).items():
            if k in old and not same(v, old[k]):
                raise Problem("%s onaydan sonra değişmiş" % k)
        self._apply(c, want)
        now = dict((k, tidy(peek(c, k))) for k in want)
        off = ["%s: %s" % (k, now[k]) for k in want if not same(now[k], want[k])]
        i = self._at(t, c.start_time, c.end_time)[0]
        undo = dict(old, arrangement_clip_index=i)
        return {"now": now, "mismatch": off}, None if None in old.values() else {"tool": "set_arrangement_clip", "arguments": undo}

    @staticmethod
    def _apply(c, want):
        for k in ("warping", "looping"):
            if k in want:
                setattr(c, k, bool(want[k]))
        for low, high in (("loop_start", "loop_end"), ("start_marker", "end_marker")):
            # Live başlangıcın bitişi geçmesine izin vermez; hangi uç önce yazılacaksa ona göre sıralanır.
            pair = [low, high]
            if low in want and high in want and want[low] >= getattr(c, high):
                pair.reverse()
            for k in pair:
                if k in want:
                    setattr(c, k, float(want[k]))
        for k in ("name", "muted", "color_index", "gain", "pitch_coarse", "pitch_fine", "warp_mode"):
            if k in want:
                setattr(c, k, want[k])

    def _put_notes(self, clip, notes, replace):
        specs = []
        for n in notes:
            kw = {"pitch": int(number(n.get("pitch"), "Nota", 0, 127)), "start_time": number(n.get("start_time"), "Nota yeri", -LIMIT),
                  "duration": number(n.get("duration"), "Nota uzunluğu", 1e-4), "velocity": number(n.get("velocity", 100), "Vurgu", 1, 127), "mute": bool(n.get("mute", False))}
            for k, low, high in (("probability", 0, 1), ("velocity_deviation", -127, 127), ("release_velocity", 0, 127)):
                if n.get(k) is not None:
                    kw[k] = number(n[k], k, low, high)
            specs.append(self._live.Clip.MidiNoteSpecification(**kw))
        if replace:
            clip.remove_notes_extended(0, 128, -(2 ** 14), 2 ** 15)
        if specs:
            clip.add_new_notes(tuple(specs))

    def write_arrangement_notes(self, a):
        c = self._clip(a, self._writable(a))
        if not c.is_midi_clip:
            raise Problem("Bu bir ses klibi, notası yok")
        old = self._notes(c)
        self._put_notes(c, a.get("notes") or [], bool(a.get("replace")))
        want = len(a.get("notes") or []) + (0 if a.get("replace") else len(old))
        count = len(self._notes(c))
        return {"note_count": count, "mismatch": [] if count == want or not a.get("replace") else ["%d nota yazıldı, %d istendi" % (count, want)]}, \
            {"tool": "write_arrangement_notes", "arguments": {"arrangement_clip_index": a["arrangement_clip_index"], "notes": old, "replace": True}}

    def edit_warp_markers(self, a):
        c = self._clip(a, self._writable(a))
        if c.is_midi_clip or not c.warping:
            raise Problem("Warp noktası yalnız warp'ı açık ses klibinde olur")
        back = []

        def find(beat):
            return next((w for w in c.warp_markers if abs(w.beat_time - beat) < EPS), None)

        for e in a.get("edits") or []:
            op, beat = e.get("op"), number(e.get("beat_time"), "Vuruş", -LIMIT)
            at = find(beat)
            if op == "add":
                if at is not None:
                    raise ValueError("Orada zaten warp noktası var")
                sample = e.get("sample_time")
                if sample is None:
                    ms = sorted(((w.beat_time, w.sample_time) for w in c.warp_markers))
                    if len(ms) < 2:
                        raise ValueError("sample_time gerekli")
                    i = min(max(sum(1 for m in ms if m[0] < beat), 1), len(ms) - 1)
                    (b0, s0), (b1, s1) = ms[i - 1], ms[i]
                    sample = s0 + (s1 - s0) * (beat - b0) / (b1 - b0)
                c.add_warp_marker(self._live.Clip.WarpMarker(number(sample, "Ses konumu", -LIMIT), beat))
                back.append({"op": "remove", "beat_time": beat})
                ok = find(beat) is not None
            elif at is None:
                raise ValueError("O vuruşta warp noktası yok")
            elif op == "remove":
                back.append({"op": "add", "beat_time": at.beat_time, "sample_time": at.sample_time})
                c.remove_warp_marker(at.beat_time)
                ok = find(beat) is None
            elif op == "move":
                by = number(e.get("distance"), "Kaydırma", -LIMIT)
                c.move_warp_marker(at.beat_time, by)
                back.append({"op": "move", "beat_time": beat + by, "distance": -by})
                ok = find(beat + by) is not None
            else:
                raise ValueError("Bilinmeyen warp işlemi")
            if not ok:
                raise RuntimeError("Live warp değişikliğini istendiği gibi uygulamadı")
        if not back:
            raise Problem("Warp işlemi yok")
        where = dict((k, a[k]) for k in ("arrangement_clip_index", "clip_index") if a.get(k) is not None)
        return {"warp_markers": self._markers(c), "mismatch": []}, {"tool": "edit_warp_markers", "arguments": dict(where, edits=back[::-1])}

    def create_arrangement_clip(self, a):
        t = self._writable(a)
        if not peek(t, "has_midi_input"):
            raise Problem("Bu bir MIDI kanalı değil")
        start, length = number(a.get("start_time"), "Başlangıç"), number(a.get("length"), "Uzunluk", EPS)
        if self._hits(t, start, start + length):
            raise Problem("Hedef aralıkta klip var")
        t.create_midi_clip(start, length)
        c = self._at(t, start, start + length)[1]
        if c is None:
            raise RuntimeError("Klip oluşmadı")
        if a.get("name"):
            c.name = a["name"]
        self._put_notes(c, a.get("notes") or [], False)
        return {"note_count": len(self._notes(c)), "mismatch": []}, {"tool": "remove_arrangement_clips", "arguments": {"ranges": [[start, start + length]]}}

    def remove_arrangement_clips(self, a):
        t = self._writable(a)
        ranges = a.get("ranges") or []
        if any(self._at(t, s, e)[1] is None for s, e in ranges):
            raise Problem("Klip artık orada değil")
        for s, e in ranges:
            t.delete_clip(self._at(t, s, e)[1])
        return {"mismatch": []}, None

    def edit_locator(self, a):
        song, op, time = self._song(), a.get("op"), number(a.get("time"), "Konum")

        def cue():
            return next((c for c in song.cue_points if abs(c.time - time) < EPS), None)

        here = cue()
        if op == "rename":
            if here is None:
                raise Problem("Orada locator yok")
            old = here.name
            here.name = a.get("name") or ""
            return {"mismatch": [] if cue().name == (a.get("name") or "") else ["Ad yazılamadı"]}, {"tool": "edit_locator", "arguments": {"op": "rename", "time": time, "name": old}}
        if op not in ("delete", "create"):
            raise Problem("Bilinmeyen locator işlemi")
        if (here is None) == (op == "delete"):
            raise Problem("Orada locator yok" if op == "delete" else "Orada zaten locator var")
        if song.is_playing:
            raise Problem("Locator için çalmayı durdur")
        old, back = here.name if here else None, song.current_song_time
        # Locator imlecin durduğu yerde açılıp kapanır; imleç bir sonraki turda yerine varır.
        song.current_song_time = time
        for _ in range(50):
            yield
            if abs(song.current_song_time - time) < EPS:
                break
        else:
            song.current_song_time = back
            raise RuntimeError("İmleç hedefe gitmedi")
        if song.is_playing:
            raise RuntimeError("Çalma başladı")
        song.set_or_delete_cue()
        yield
        done = (cue() is None) == (op == "delete")
        if done and op == "create" and a.get("name"):
            try:
                cue().name = a["name"]
            except Exception:
                pass  # Live 11 ad yazdırmaz
        song.current_song_time = back
        yield
        undo = {"op": "create" if op == "delete" else "delete", "time": time}
        if op == "delete" and old:
            undo["name"] = old
        return {"mismatch": [] if done else ["Locator değişmedi"]}, {"tool": "edit_locator", "arguments": undo}

    # -- yürütme ------------------------------------------------------------------------------------------------

    def supported(self):
        tracks = list(self._song().tracks)
        have = set(self.READS + self.WRITES)
        if not any(callable(peek(t, "create_midi_clip")) for t in tracks):
            have.discard("create_arrangement_clip")
        return sorted(have)

    def _run(self, tool, a):
        """Üreteç: yield, Live'a bir tur bırakır. Sonuç StopIteration.value ile döner."""
        if tool == "hello":
            return {"version": VERSION, "live_version": self._version, "tools": self.supported()}
        if tool in self.READS:
            return getattr(self, tool)(a)
        if tool not in self.WRITES:
            raise Problem("Bilinmeyen komut")
        before = self._digest(self._state(a))
        song = self._song()
        cursor = None if song.is_playing else song.current_song_time
        grouped = not inspect.isgeneratorfunction(getattr(type(self), tool))
        if grouped and callable(peek(song, "begin_undo_step")):
            song.begin_undo_step()
        try:
            work = getattr(self, tool)(a)
            if inspect.isgenerator(work):
                work = yield from work
            result, undo = work
        finally:
            if grouped and callable(peek(song, "end_undo_step")):
                song.end_undo_step()
            # Klip yerleştirmek Live'ın imlecini de taşır, ama yeni yeri hemen okunmayabilir; bu yüzden bakmadan geri konur.
            if tool in self.PLACES and cursor is not None and not song.is_playing:
                song.current_song_time = cursor
        if undo is not None and a.get("track_index") is not None:
            undo["arguments"]["track_index"] = a["track_index"]
        result.update(digest_before=before, digest_after=self._digest(self._state(a)), undo=undo)
        return result

    def _changed(self, before, a):
        try:
            return self._digest(self._state(a)) != before
        except Exception:
            return True

    def tick(self):
        """Live'ın ana iş parçacığında çağrılır. Komutlar sırayla, biri bitmeden öteki başlamadan yürür."""
        if self._busy:
            return
        self._busy = True
        try:
            while True:
                if self._active is None:
                    with self._lock:
                        if not self._queue:
                            return
                        job = self._queue.popleft()
                        if job["cancelled"]:
                            continue
                        job["started"] = True
                    before = None
                    if job["tool"] in self.WRITES:
                        try:
                            before = self._digest(self._state(job["arguments"]))
                        except Exception:
                            pass
                    self._active = (job, self._run(job["tool"], job["arguments"]), before)
                job, work, before = self._active
                try:
                    next(work)
                    return  # komut Live'dan bir tur bekliyor
                except StopIteration as e:
                    job["reply"] = {"ok": True, "data": e.value}
                except Problem as e:
                    job["reply"] = {"ok": False, "error": str(e), "applied": False}
                except Exception as e:
                    self._log("Overtone Pilot: %s: %r" % (job["tool"], e))
                    job["reply"] = {"ok": False, "error": str(e) or type(e).__name__, "applied": before is not None and self._changed(before, job["arguments"])}
                self._active = None
                job["done"].set()
        finally:
            self._busy = False

    # -- ağ -----------------------------------------------------------------------------------------------------

    def start(self):
        s = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
        s.bind(("127.0.0.1", 0))
        s.listen(4)
        self._server, self._running = s, True
        folder = os.path.dirname(self._file)
        if not os.path.isdir(folder):
            os.makedirs(folder)
        temp = self._file + ".tmp"
        with open(temp, "w") as f:
            json.dump({"port": s.getsockname()[1], "token": self._token, "version": VERSION, "live_version": self._version}, f)
        os.replace(temp, self._file)
        threading.Thread(target=self._accept, name="OvertonePilot", daemon=True).start()

    def stop(self):
        self._running = False
        for s in [self._server] + list(self._clients):
            try:
                s.close()
            except Exception:
                pass
        try:
            with open(self._file) as f:
                mine = json.load(f).get("token") == self._token
            if mine:
                os.remove(self._file)
        except Exception:
            pass

    def _accept(self):
        while self._running:
            try:
                client, _ = self._server.accept()
            except OSError:
                return
            self._clients.add(client)
            threading.Thread(target=self._serve, args=(client,), daemon=True).start()

    def _serve(self, client):
        try:
            with client, client.makefile("rb") as lines:
                while self._running:
                    line = lines.readline(MAX_LINE)
                    if not line.endswith(b"\n"):
                        return
                    try:
                        q = json.loads(line.decode("utf-8"))
                        ok = hmac.compare_digest(str(q["token"]).encode("utf-8"), self._token.encode("utf-8"))
                    except Exception:
                        return  # Pilot'un konuşmadığı bir dil; yanıt verilmez
                    if not ok:
                        return
                    reply = self._ask(str(q.get("tool")), q.get("arguments") or {})
                    reply["id"] = q.get("id")
                    client.sendall(json.dumps(reply).encode("utf-8") + b"\n")
        except OSError:
            pass
        finally:
            self._clients.discard(client)

    def _ask(self, tool, arguments, timeout=60.0):
        job = {"tool": tool, "arguments": arguments, "done": threading.Event(), "started": False, "cancelled": False, "reply": None}
        with self._lock:
            self._queue.append(job)
        if not job["done"].wait(timeout):
            with self._lock:
                if not job["started"]:
                    job["cancelled"] = True
                    return {"ok": False, "error": "Live yanıt vermedi", "applied": False}
            return {"ok": False, "error": "Live komutu zamanında bitirmedi", "applied": None}
        return job["reply"]
