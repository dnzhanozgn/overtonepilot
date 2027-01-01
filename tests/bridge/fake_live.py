"""Live'ın bu köprüde kullanılan kısmının sahtesi. Üst üste gelen klibi Live gibi kırpar."""
import copy
import os
import sys
import time
import types

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "bridge", "OvertonePilot"))
import core  # noqa: E402


class Obj(object):
    def __init__(self, **k):
        self.__dict__.update(k)


class Clip(Obj):
    def __init__(self, name, start, end, midi=False, notes=(), markers=((0, 0), (4, 2)), **k):
        d = dict(name=name, start_time=float(start), end_time=float(end), is_midi_clip=midi, color_index=3, muted=False, looping=True,
                 loop_start=0.0, loop_end=float(end - start), start_marker=0.0, end_marker=float(end - start))
        if not midi:
            d.update(gain=0.4, gain_display_string="0.0 dB", pitch_coarse=0, pitch_fine=0.0, warping=True, warp_mode=4,
                     warp_markers=[Obj(beat_time=float(b), sample_time=float(s)) for b, s in markers])
        d.update(k)
        self.notes = [Obj(**n) for n in notes]
        Obj.__init__(self, **d)

    def get_all_notes_extended(self):
        return list(self.notes)

    def remove_notes_extended(self, p, ps, t, ts):
        self.notes = []

    def add_new_notes(self, specs):
        self.notes += list(specs)

    def add_warp_marker(self, m):
        self.warp_markers = sorted(self.warp_markers + [m], key=lambda w: w.beat_time)

    def remove_warp_marker(self, beat):
        self.warp_markers = [w for w in self.warp_markers if w.beat_time != beat]

    def move_warp_marker(self, beat, by):
        next(w for w in self.warp_markers if w.beat_time == beat).beat_time += by


class Slot(Obj):
    @property
    def has_clip(self):
        return self.clip is not None


class Track(Obj):
    def __init__(self, song, name, clips=(), midi=False, slots=(None,), modern=True):
        self.song, self.name, self.is_frozen, self.has_midi_input = song, name, False, midi
        self.arrangement_clips, self.clip_slots = list(clips), [Slot(clip=c) for c in slots]
        if modern:
            self.create_midi_clip = lambda start, length: self._place(Clip("", start, start + length, True))

    def _place(self, new):
        out = []
        for c in self.arrangement_clips:
            if c.end_time <= new.start_time or c.start_time >= new.end_time:
                out.append(c)
                continue
            if c.start_time < new.start_time:
                left = copy.deepcopy(c, {id(self): self})
                left.end_time = new.start_time
                out.append(left)
            if c.end_time > new.end_time:
                right = copy.deepcopy(c, {id(self): self})
                right.start_time = new.end_time
                out.append(right)
        self.arrangement_clips = sorted(out + [new], key=lambda c: c.start_time)

    def duplicate_clip_to_arrangement(self, clip, at):
        if self.song.fail_after is not None:
            if self.song.fail_after == 0:
                raise RuntimeError("Live hata verdi")
            self.song.fail_after -= 1
        assert clip in self.arrangement_clips or any(s.clip is clip for s in self.clip_slots)
        new = copy.deepcopy(clip)
        new.start_time, new.end_time = float(at), float(at + clip.end_time - clip.start_time)
        self._place(new)
        self.song.current_song_time = float(at)

    def delete_clip(self, clip):
        self.arrangement_clips.remove(clip)


class Song(object):
    def __init__(self, modern=True):
        self.is_playing = self.record_mode = False
        self.fail_after = None
        self._time, self._next, self.modern = 5.0, None, modern
        self.cue_points = [Obj(name="Giriş", time=0.0), Obj(name="Kapanış", time=160.0)]
        guitar = Clip("Gitar", 16, 24, pitch_coarse=11, markers=[(i, i * 0.43 + (i % 3) * 0.01) for i in range(13)])
        bass = Clip("SubLab", 0, 8, True, [dict(pitch=36, start_time=1.0, duration=0.5, velocity=100.0, mute=False, probability=1.0, velocity_deviation=0.0, release_velocity=64.0)])
        self.tracks = [Track(self, "Davul", [Clip("Loop", 0, 8), Clip("Loop", 8, 16)], modern=modern), Track(self, "Gitar", [guitar], modern=modern),
                       Track(self, "Bas", [bass], True, modern=modern)]

    @property
    def last_event_time(self):
        return max(c.end_time for t in self.tracks for c in t.arrangement_clips)

    @property
    def current_song_time(self):
        return self._time

    @current_song_time.setter
    def current_song_time(self, v):
        self._next = v

    def settle(self):
        """Gerçek Live gibi: imleç bir sonraki turda yerine varır."""
        if self._next is not None:
            self._time, self._next = self._next, None

    def set_or_delete_cue(self):
        here = [c for c in self.cue_points if c.time == self._time]
        self.cue_points = [c for c in self.cue_points if c not in here] if here else self.cue_points + [Obj(name="3", time=self._time)]


LIVE = types.SimpleNamespace(Clip=types.SimpleNamespace(WarpMarker=lambda s, b: Obj(sample_time=s, beat_time=b), MidiNoteSpecification=lambda **k: Obj(**k)))


def make(modern=True, state_file=None):
    song = Song(modern)
    return song, core.Bridge(lambda: song, LIVE, "12.4.17" if modern else "11.3.43", lambda m: None, state_file)


if __name__ == "__main__":
    # C# testi için: sahte Live'ı gerçek soket üzerinden sunar, stdin kapanınca çıkar.
    import threading
    song, bridge = make(sys.argv[2:] != ["11"], sys.argv[1])
    bridge.start()
    print("ready", flush=True)
    end = threading.Event()
    threading.Thread(target=lambda: (sys.stdin.read(), end.set()), daemon=True).start()
    while not end.is_set():
        bridge.tick()
        song.settle()
        time.sleep(0.005)
    bridge.stop()
