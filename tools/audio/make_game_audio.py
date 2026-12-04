"""Generates every sound effect and both music loops of AR Robot Battle (original, synthesised from code).

    python tools/audio/make_game_audio.py

Writes into Assets/Game/Audio/Resources/ARRB/ (Sfx/*.wav, Music/*.ogg), which GameAudio loads at runtime.
The style matches the visuals: bright, bouncy, toy-like synths: plucks, bells, chiptune leads, punchy drums.
"""
import os
import sys

import numpy as np
import soundfile as sf

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from synth import *  # noqa: E402,F401,F403

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
OUT = os.path.join(ROOT, "Assets", "Game", "Audio", "Resources", "ARRB")
rng = np.random.default_rng(20261203)


# =============================================================================================== instruments
def kick(level=1.0):
    d = 0.32
    f = 48 + 120 * np.exp(-times(d) / 0.03)
    x = osc(f, d) * decay(d, 0.11, 0.001)
    click = hp(noise(0.008, rng), 2500) * decay(0.008, 0.002)
    x[:len(click)] += click * 0.4
    return soft_clip(x * 1.3, 1.4) * level


def clap(level=1.0):
    d = 0.3
    n = noise(d, rng)
    t = times(d)
    e = np.zeros_like(t)
    for k, off in enumerate((0.0, 0.011, 0.022)):
        m = t >= off
        e[m] += np.exp(-(t[m] - off) / (0.006 if k < 2 else 0.07))
    return bp(n, 1400, 0.9) * e * 1.4 * level


def snare(level=1.0):
    d = 0.22
    tone = osc(sweep(260, 180, d), d) * decay(d, 0.04)
    nz = hp(noise(d, rng), 1800) * decay(d, 0.07)
    return (tone * 0.6 + nz * 0.8) * level


def hat(open_=False, level=1.0):
    d = 0.35 if open_ else 0.06
    metal = sum(osc(f, d, "square") for f in (2470, 3310, 4190, 5370, 6620)) / 5
    x = hp(noise(d, rng) * 0.7 + metal * 0.5, 7000)
    return x * decay(d, 0.12 if open_ else 0.018, 0.0005) * level


def crash(level=1.0):
    d = 1.8
    metal = sum(osc(f, d, "square") for f in (3120, 4470, 5810, 7230)) / 4
    x = hp(noise(d, rng) * 0.8 + metal * 0.3, 4200)
    return x * decay(d, 0.55, 0.001) * level


def shaker(level=1.0, accent=1.0):
    d = 0.09
    t = times(d)
    e = np.minimum(1, t / 0.012) * np.exp(-t / 0.028)
    return bp(noise(d, rng), 6500, 1.2) * e * level * accent


def rim(level=1.0):
    d = 0.08
    x = osc(1750, d) * decay(d, 0.012) + bp(noise(d, rng), 2600, 3) * decay(d, 0.01)
    return x * level


def bass_pluck(m, gate):
    d = gate + 0.08
    f = midi_hz(m)
    x = osc(f, d, "square", pw=0.45) * 0.6 + osc(f, d, "sine") * 0.7
    cut = 260 + 1900 * np.exp(-times(d) / 0.07)
    x = lp(x, cut, 1.4)
    return x * adsr(d, gate, 0.003, 0.15, 0.55, 0.04)


def stab(notes, gate):
    d = gate + 0.1
    x = 0
    for m in notes:
        f = midi_hz(m)
        for det in (-0.07, 0.07):
            x = x + osc(f * 2 ** (det / 12), d, "saw", phase=rng.random())
    cut = 700 + 3800 * np.exp(-times(d) / 0.05)
    x = lp(x / (2 * len(notes)), cut, 0.9)
    return x * adsr(d, gate, 0.002, 0.09, 0.25, 0.05)


def lead(m, gate):
    d = gate + 0.12
    t = times(d)
    vib = 1 + (2 ** (0.22 / 12) - 1) * np.sin(2 * np.pi * 5.6 * t) * np.clip((t - 0.14) / 0.15, 0, 1)
    f = midi_hz(m) * vib
    x = osc(f, d, "square", pw=0.28) * 0.65 + osc(f * 2 ** (0.08 / 12), d, "square", pw=0.5) * 0.35
    x = lp(x, 4200, 0.8)
    return x * adsr(d, gate, 0.008, 0.25, 0.75, 0.07)


def bell(m, gate, tau=0.28):
    d = gate + tau * 4
    t = times(d)
    f = midi_hz(m)
    x = fm(f, d, 3.5, 1.6, np.exp(-t / 0.08)) * 0.6 + osc(f, d) * 0.6
    return x * decay(d, tau, 0.001)


def epiano(m, gate):
    d = gate + 0.5
    t = times(d)
    f = midi_hz(m)
    body = fm(f, d, 1.0, 1.1, np.exp(-t / 0.5))
    tine = fm(f, d, 14.0, 0.9, np.exp(-t / 0.02)) * 0.25
    return (body + tine) * adsr(d, gate, 0.003, 1.1, 0.35, 0.3)


def sub_bass(m, gate):
    d = gate + 0.1
    f = midi_hz(m)
    x = osc(f, d) * 0.85 + osc(f, d, "tri") * 0.3
    return lp(x, 500) * adsr(d, gate, 0.012, 0.35, 0.7, 0.08)


def marimba(m, gate):
    d = gate + 0.6
    t = times(d)
    f = midi_hz(m)
    x = osc(f, d) * np.exp(-t / 0.4) + osc(f * 4, d) * 0.35 * np.exp(-t / 0.05) + osc(f * 10, d) * 0.08 * np.exp(-t / 0.012)
    return x * np.minimum(1, t / 0.002)


def pad(notes, gate):
    d = gate + 0.6
    x = 0
    for m in notes:
        f = midi_hz(m)
        for det in (-0.12, 0.0, 0.12):
            x = x + osc(f * 2 ** (det / 12), d, "saw", phase=rng.random())
    x = lp(x / (3 * len(notes)), 900, 0.7)
    return x * adsr(d, gate, 0.35, 1.0, 0.8, 0.5)


def brass(notes, gate):
    d = gate + 0.15
    x = 0
    for m in notes:
        f = midi_hz(m)
        for det in (-0.06, 0.06):
            x = x + osc(f * 2 ** (det / 12), d, "saw", phase=rng.random())
    t = times(d)
    cut = 600 + 3000 * np.minimum(1, t / 0.04) * np.exp(-t / 0.25) + 900
    x = lp(x / (2 * len(notes)), cut, 1.1)
    return x * adsr(d, gate, 0.015, 0.2, 0.7, 0.08)


# =============================================================================================== music helpers
TRIADS = {"M": [0, 4, 7], "m": [0, 3, 7], "maj7": [0, 4, 7, 11], "m7": [0, 3, 7, 10], "7": [0, 4, 7, 10],
          "7sus": [0, 5, 7, 10]}


def voice(root_pc, quality, low):
    """Close voicing with every note in [low, low + 12)."""
    return sorted(low + ((root_pc + iv - low) % 12) for iv in TRIADS[quality])


def parse_melody(text):
    """Tokens = one step each: a MIDI number starts a note, '.' holds it, '_' is a rest."""
    notes, cur = [], None
    for i, tok in enumerate(text.split()):
        if tok == ".":
            if cur is not None:
                cur[1] += 1
            continue
        if cur is not None:
            notes.append(tuple(cur))
            cur = None
        if tok != "_":
            cur = [int(tok), 1, i]
    if cur is not None:
        notes.append(tuple(cur))
    return [(start, length, m) for m, length, start in notes]


class Track:
    """A mono instrument buffer plus its mix settings."""

    def __init__(self, total, pan_=0.0, gain=1.0, reverb=0.0, delay=None):
        self.buf = np.zeros(total)
        self.pan, self.gain, self.reverb, self.delay = pan_, gain, reverb, delay

    def add(self, x, t):
        mix_into(self.buf, x, int(round(t * SR)))


def render_mix(tracks, length_s, reverb_s=1.6):
    """Mixes the tracks, adds reverb and wraps everything past the loop end back to the start (seamless loop)."""
    total = len(tracks[0].buf)
    dry = np.zeros((total, 2))
    send = np.zeros((total, 2))
    for tr in tracks:
        st = pan(tr.buf * tr.gain, tr.pan)
        if tr.delay is not None:
            st = delay_pingpong(st, *tr.delay)[:total]
        dry += st
        send += st * tr.reverb
    wet = convolve_stereo(send, reverb_ir(reverb_s, rng))[:total]
    mix = dry + wet * 0.9
    mix = np.stack([hp(mix[:, c], 28) for c in range(2)], 1)    # before the wrap, so the loop point stays smooth
    n = n_of(length_s)
    out = mix[:n].copy()
    tail = mix[n:]
    while len(tail):
        k = min(n, len(tail))
        out[:k] += tail[:k]
        tail = tail[k:]
    out = soft_clip(normalize(out, -0.5) * 1.15, 1.2)
    return normalize(out, -1.0)


# =============================================================================================== drive music
def make_drive_music():
    """'Tin Can Grand Prix': upbeat kart-racer synth-pop, 128 BPM, D major, 32 bars (60 s) loop."""
    bpm, tr = 128, 2
    beat = 60 / bpm
    bar = beat * 4
    s16 = beat / 4
    bars = 32
    length = bars * bar
    total = n_of(length + 4)

    A = [(0, "M"), (7, "M"), (9, "m"), (5, "M"), (0, "M"), (7, "M"), (5, "M"), (7, "M")]
    B = [(9, "m"), (5, "M"), (0, "M"), (7, "M"), (9, "m"), (5, "M"), (2, "m"), (7, "M")]
    mel_a = parse_melody(
        "76 . 79 . 84 . 83 81 | 79 . . 74 79 . 81 79 | 76 . 72 . 76 . 79 . | 77 . 76 77 81 . 79 . | "
        "76 . 79 . 84 . 86 84 | 83 . 79 . 74 . 79 81 | 81 . 77 . 81 84 83 81 | 79 . . . 74 76 77 79".replace("|", ""))
    mel_b = parse_melody(
        "72 . _ 72 76 . 81 . | 79 . 77 . 76 . 72 . | 74 . _ 74 76 . 79 . | 79 . . . _ _ 74 79 | "
        "84 . 83 . 81 . 76 . | 81 . 79 . 77 . 76 77 | 74 . 77 . 81 . 86 . | 83 . . . 79 . 74 .".replace("|", ""))

    drums = Track(total, 0.0, 1.0, 0.06)
    hats = Track(total, 0.25, 1.0, 0.05)
    bass = Track(total, 0.0, 0.55, 0.0)
    stabs = Track(total, -0.3, 0.55, 0.18)
    lead_t = Track(total, 0.12, 0.34, 0.22, delay=(s16 * 3, 0.32, 5, 2600))
    arp = Track(total, -0.45, 0.2, 0.3, delay=(s16 * 3, 0.25, 4, 3500))

    kick_s, clap_s, ch, oh, cr, sn = kick(), clap(0.7), hat(False, 0.45), hat(True, 0.35), crash(0.5), snare(0.6)
    for b in range(bars):
        sec = b // 8
        prog = A if sec < 2 else B
        root, q = prog[b % 8]
        t0 = b * bar
        full = sec > 0
        last = b == bars - 1
        # drums
        for st in range(16):
            t = t0 + st * s16
            if st % 4 == 0 and not (last and st >= 12):
                drums.add(kick_s, t)
            if full and st == 14 and b % 2 == 1:
                drums.add(kick_s * 0.7, t)
            if st in (4, 12) and not (last and st == 12):
                drums.add(clap_s, t)
            if full or st % 2 == 0:
                hats.add(ch * (1.0 if st % 4 == 2 else 0.55), t)
            if full and st % 4 == 2 and sec >= 1:
                hats.add(oh * 0.6, t)
        if last:   # snare fill into the loop
            for k, st in enumerate(range(8, 16)):
                drums.add(sn * (0.45 + 0.08 * k), t0 + st * s16)
        if b % 8 == 0:
            drums.add(cr, t0)
        # bass: bouncy octaves
        rb = 36 + tr + root
        if rb > 45:
            rb -= 12
        pattern = [0, 12, 0, 12, 0, 12, 7, 12]
        for k, iv in enumerate(pattern):
            bass.add(bass_pluck(rb + iv, s16 * 1.6), t0 + k * 2 * s16)
        # offbeat chord stabs
        ch_notes = [m + tr for m in voice(root, q, 57)]
        for st in (2, 6, 10, 14):
            stabs.add(stab(ch_notes, s16 * 1.2), t0 + st * s16)
        # arpeggio (second half of each section pair)
        if sec in (1, 3):
            arp_notes = [m + 12 for m in ch_notes] + [ch_notes[0] + 24]
            seq = arp_notes + arp_notes[-2:0:-1]
            for st in range(16):
                arp.add(bell(seq[st % len(seq)], s16, 0.12), t0 + st * s16)
    # lead melody, every section
    for sec in range(4):
        mel = mel_a if sec < 2 else mel_b
        for start, ln, m in mel:
            t = sec * 8 * bar + start * 2 * s16
            lead_t.add(lead(m + tr, ln * 2 * s16 * 0.92), t)
    return render_mix([drums, hats, bass, stabs, lead_t, arp], length, 1.4)


# =============================================================================================== menu music
def make_menu_music():
    """'Garage Lounge': relaxed, swung electric-piano groove, 92 BPM, F major, 16 bars loop."""
    bpm = 92
    beat = 60 / bpm
    bar = beat * 4
    swing = 0.6
    bars = 16
    length = bars * bar
    total = n_of(length + 4)

    def at(b, eighth):   # swung eighth-note time
        whole, odd = divmod(eighth, 2)
        return b * bar + whole * beat + (beat * swing if odd else 0)

    pc = {"C": 0, "D": 2, "E": 4, "F": 5, "G": 7, "A": 9, "Bb": 10}
    prog = [[("F", "maj7")], [("E", "m7"), ("A", "7")], [("D", "m7")], [("C", "m7"), ("F", "7")],
            [("Bb", "maj7")], [("A", "m7"), ("D", "7")], [("G", "m7")], [("C", "7sus"), ("C", "7")]]
    mel2 = parse_melody(
        "_ _ 69 72 76 . 74 72 | 74 . 72 . 73 . 76 . | 77 . . 76 74 . 72 . | 70 . 72 . 75 . 74 72 | "
        "74 . . 69 70 74 77 . | 76 . 72 . 78 . 74 . | 77 . 74 70 72 . 74 . | 72 . . . 70 . 67 .".replace("|", ""))
    mel1 = parse_melody(
        "_ _ _ _ 76 . 77 . | _ _ _ _ _ _ _ _ | _ _ _ _ 74 . 72 . | _ _ _ _ _ _ _ _ | "
        "_ _ _ _ 74 . 77 . | _ _ _ _ _ _ _ _ | _ _ _ _ 74 . 70 . | _ _ _ _ _ _ _ _".replace("|", ""))

    ep = Track(total, -0.15, 0.42, 0.3)
    bass = Track(total, 0.0, 0.62, 0.02)
    drums = Track(total, 0.0, 0.8, 0.1)
    shak = Track(total, 0.35, 0.55, 0.1)
    mel = Track(total, 0.2, 0.36, 0.35, delay=(beat * 0.75, 0.3, 4, 3000))
    pd = Track(total, 0.0, 0.16, 0.4)

    k_s, r_s = kick(0.7), rim(0.45)
    for b in range(bars):
        chords = prog[b % 8]
        half = len(chords) == 2
        for ci, (name, q) in enumerate(chords):
            e0 = ci * 4
            notes = voice(pc[name], q, 53)
            seg = (4 if half else 8)
            ep.add(sum(epiano(m, beat * (1.4 if half else 1.8)) for m in notes) / len(notes), at(b, e0))
            if not half:
                ep.add(sum(epiano(m, beat * 0.45) for m in notes) / len(notes) * 0.7, at(b, e0 + 3))
                ep.add(sum(epiano(m, beat * 0.45) for m in notes) / len(notes) * 0.6, at(b, e0 + 6))
            pd.add(pad(notes, beat * seg / 2), at(b, e0))
            r = 36 + ((pc[name] - 36) % 12)
            bass.add(sub_bass(r, beat * (1.3 if half else 1.4)), at(b, e0))
            if half:
                bass.add(sub_bass(r + 7 if r + 7 < 48 else r - 5, beat * 0.4), at(b, e0 + 3))
            else:
                bass.add(sub_bass(r, beat * 0.4), at(b, e0 + 3))
                bass.add(sub_bass(r + 7 if r + 7 < 48 else r - 5, beat * 0.9), at(b, e0 + 4))
                bass.add(sub_bass(r + 12 if r + 12 < 52 else r, beat * 0.4), at(b, e0 + 7))
        for e in range(8):
            shak.add(shaker(0.8, 1.0 if e % 2 else 0.6), at(b, e))
        drums.add(k_s, at(b, 0))
        drums.add(k_s * 0.6, at(b, 5))
        drums.add(r_s, at(b, 2))
        drums.add(r_s, at(b, 6))
    for b0, m_list in ((0, mel1), (8, mel2)):
        for start, ln, m in m_list:
            t = at(b0 + start // 8, start % 8)
            mel.add(marimba(m, ln * beat * 0.5), t)
    return render_mix([ep, bass, drums, shak, mel, pd], length, 2.2)


# =============================================================================================== sound effects
def seq(parts, total):
    buf = np.zeros(n_of(total))
    for t, x in parts:
        mix_into(buf, x, int(round(t * SR)))
    return buf


def blip(m, d, shape="square", tau=0.04, pw=0.5, cut=3500):
    x = osc(midi_hz(m), d, shape, pw=pw)
    if shape in ("square", "saw"):
        x = lp(x, cut)
    return x * decay(d, tau, 0.002)


def whoosh(f0, f1, d, q=1.5):
    t = times(d)
    env = np.sin(np.pi * np.clip(t / d, 0, 1)) ** 1.5
    return bp(noise(d, rng), sweep(f0, f1, d), q) * env


def sparkle(d, count, lo=78, hi=100, start=0.0):
    buf = np.zeros(n_of(d))
    for _ in range(count):
        t = start + rng.random() * (d - start - 0.15)
        m = rng.integers(lo, hi)
        mix_into(buf, bell(m, 0.02, 0.06) * rng.uniform(0.2, 0.5), int(t * SR))
    return buf


def room(x, amount=0.25, seconds=0.8):
    wet = convolve_stereo(x, reverb_ir(seconds, rng, 6000))[:, 0]
    out = np.zeros(len(wet))
    out[:len(x)] += x
    return out + wet * amount


def sfx():
    s = {}
    # --- menu
    s["ui_move"] = (osc(1480, 0.06) + 0.4 * osc(2960, 0.06)) * decay(0.06, 0.018, 0.001), -12
    s["ui_select"] = seq([(0, blip(84, 0.08, tau=0.035)), (0.055, blip(91, 0.12, tau=0.05))], 0.2), -6
    s["ui_back"] = seq([(0, blip(86, 0.08, tau=0.035)), (0.055, blip(79, 0.12, tau=0.05))], 0.2), -7
    s["ui_open"] = room(seq([(0, whoosh(700, 4000, 0.28) * 0.5), (0.04, bell(79, 0.05, 0.15)),
                             (0.09, bell(84, 0.05, 0.15)), (0.14, bell(88, 0.05, 0.25))], 0.6), 0.3), -5
    s["ui_close"] = room(seq([(0, whoosh(4000, 600, 0.25) * 0.5), (0.03, bell(88, 0.05, 0.1)),
                              (0.08, bell(81, 0.05, 0.18))], 0.45), 0.25), -7
    # --- steering wheel
    d = 0.12
    grab = osc(sweep(260, 560, d), d) * decay(d, 0.04) + bp(noise(d, rng), 2600, 4) * decay(d, 0.012) * 0.5
    s["wheel_grab"] = grab, -8
    d = 0.1
    s["wheel_release"] = osc(sweep(520, 240, d), d) * decay(d, 0.035), -12
    d = 0.07
    s["wheel_lock"] = bp(noise(d, rng), 950, 5) * decay(d, 0.012) * 2.5 + osc(430, d) * decay(d, 0.018) * 0.6, -9
    # --- robot / driving
    d = 0.5
    up = osc(sweep(110, 470, 0.32), 0.32, "saw")
    up = lp(up, sweep(400, 5000, 0.32), 2.0) * np.minimum(1, times(0.32) / 0.02)
    s["motors_on"] = seq([(0, up * 0.8), (0.3, blip(88, 0.1, tau=0.04)), (0.36, blip(95, 0.14, tau=0.06))], d), -5
    d = 0.45
    down = osc(sweep(460, 85, d), d, "saw")
    s["motors_off"] = lp(down, sweep(3500, 250, d), 1.6) * decay(d, 0.25, 0.005), -6
    beeps = [(i * 0.1, blip(83 if i % 2 == 0 else 78, 0.09, "square", tau=0.2, pw=0.5, cut=3000) * 0.8) for i in range(4)]
    s["estop"] = seq([(0, kick(0.8))] + beeps, 0.55), -3
    s["robot_connected"] = room(seq([(0.0, bell(72, 0.05)), (0.07, bell(76, 0.05)), (0.14, bell(79, 0.05)),
                                     (0.21, bell(84, 0.3, 0.4))], 1.0), 0.25), -5
    parts, t = [], 0.0
    for m, ln in ((67, 0.22), (66, 0.22), (65, 0.22), (64, 0.7)):
        tt = times(ln + 0.05)
        vib = 1 + 0.012 * np.sin(2 * np.pi * 6 * tt) * np.clip((tt - 0.1) / 0.1, 0, 1)
        x = osc(midi_hz(m - 12) * vib, ln + 0.05, "saw")
        wah = 500 + 1400 * np.sin(np.pi * np.clip(tt / ln, 0, 1)) ** 0.7
        parts.append((t, lp(x, wah, 3.0) * adsr(ln + 0.05, ln, 0.02, 0.3, 0.8, 0.04)))
        t += ln
    s["robot_lost"] = seq(parts, 1.5), -5
    buzz = lambda: lp(osc(140, 0.09, "square") + osc(147, 0.09, "square"), 1300) * adsr(0.09, 0.08, 0.003, 0.1, 0.9, 0.01)
    s["denied"] = seq([(0, buzz()), (0.13, buzz())], 0.3), -6
    s["next_robot"] = seq([(0, whoosh(600, 3200, 0.2)), (0.17, blip(91, 0.1, "sine", tau=0.04))], 0.32), -7
    s["failsafe"] = seq([(0, blip(84, 0.07, "tri", tau=0.05)), (0.12, blip(84, 0.07, "tri", tau=0.05))], 0.25), -6
    # --- arena
    arp = [(i * 0.05, bell(m, 0.03, 0.25)) for i, m in enumerate((79, 83, 86, 91, 95))]
    shimmer = hp(noise(1.2, rng), 7000) * np.exp(-times(1.2) / 0.3) * 0.12
    s["arena_calibrated"] = room(seq(arp + [(0.05, shimmer), (0.0, sparkle(1.2, 10, start=0.2))], 1.4), 0.35, 1.2), -4
    d1, d2 = 0.16, 0.28
    uh = (osc(midi_hz(72), d1) + 0.3 * osc(midi_hz(72), d1, "tri")) * adsr(d1, 0.13, 0.01, 0.2, 0.7, 0.02)
    oh_f = midi_hz(67) * np.where(times(d2) > 0.15, 2 ** (-2.5 * (times(d2) - 0.15) / 12 / 0.13), 1)
    oh = (osc(oh_f, d2) + 0.3 * osc(oh_f, d2, "tri")) * adsr(d2, 0.24, 0.01, 0.2, 0.7, 0.03)
    s["arena_problem"] = seq([(0, uh), (0.18, oh)], 0.5), -6
    # --- session
    fan = [(0.0, brass([60, 64, 67, 72], 0.1)), (0.14, brass([60, 64, 67, 72], 0.1)),
           (0.28, brass([65, 69, 72, 77], 0.14)), (0.46, brass([67, 71, 74, 79], 0.75)),
           (0.46, crash(0.25)), (0.0, kick(0.5)), (0.46, kick(0.6))]
    s["session_start"] = room(seq([(t, x) for t, x in fan], 1.6), 0.3, 1.2), -3
    bub = lambda f0, f1, d: osc(sweep(f0, f1, d), d) * decay(d, d * 0.45, 0.001)
    s["player_join"] = seq([(0, bub(380, 1150, 0.07)), (0.07, bub(560, 1700, 0.08))], 0.22), -7
    s["player_leave"] = seq([(0, bub(1300, 420, 0.08)), (0.09, bub(900, 300, 0.1))], 0.25), -8
    # --- karts (3D)
    d = 0.42
    t = times(d)
    boing = osc(170 * (1 + 0.38 * np.sin(2 * np.pi * 15 * t) * np.exp(-t / 0.14)), d) * decay(d, 0.16)
    thud = osc(sweep(140, 60, 0.08), 0.08) * decay(0.08, 0.03)
    smack = lp(noise(0.03, rng), 1800) * decay(0.03, 0.008)
    s["kart_bump"] = seq([(0, boing * 0.7), (0, thud), (0, smack * 0.7)], d), -4
    d = 0.4
    pop = osc(sweep(220, 950, 0.04), 0.06) * decay(0.06, 0.03)
    s["kart_spawn"] = seq([(0, pop), (0.03, sparkle(0.37, 5, 84, 100))], d), -7
    d = 0.3
    t = times(d)
    s["tracking_lost"] = osc(sweep(720, 240, d) * (1 + 0.03 * np.sin(2 * np.pi * 18 * t)), d, "tri") * decay(d, 0.12), -10
    d = 0.18
    s["tracking_found"] = osc(sweep(300, 820, 0.1), d, "tri") * decay(d, 0.07), -11
    # --- race start and shifter (no rng here: the sounds above and the loops below stay byte-identical)
    d = 0.32
    s["countdown_tick"] = (blip(81, d, "square", tau=0.16, pw=0.5, cut=4200)
                           + 0.35 * blip(93, d, "sine", tau=0.08)), -6
    d = 0.9
    go = sum(blip(m, d, "saw", tau=0.35, cut=5200) for m in (81, 85, 88, 93)) * 0.5
    go += osc(sweep(220, 880, 0.12), d) * decay(d, 0.05) * 0.6
    thump = osc(sweep(150, 45, 0.18), 0.18) * decay(0.18, 0.07)
    s["countdown_go"] = seq([(0, thump), (0, go)], 1.0), -3
    d = 0.11
    clunk = osc(sweep(300, 110, d), d) * decay(d, 0.03)
    s["gear_shift"] = seq([(0, clunk), (0, blip(76, 0.03, "square", tau=0.006, cut=2500) * 0.6)], d), -8
    # --- ignition key: ratchet clicks, a starter crank and a rev (on); a click and a spin-down (off)
    click = blip(98, 0.025, "square", tau=0.004, cut=6000)
    d = 0.4
    crank = lp(osc(sweep(52, 68, d), d, "saw"), 900) * (0.55 + 0.45 * osc(11.0, d, "square")) * decay(d, 0.5, 0.01)
    d2 = 0.45
    rev = lp(osc(sweep(80, 230, d2), d2, "saw"), 1800) * decay(d2, 0.22, 0.03)
    s["key_on"] = seq([(0, click), (0.05, click * 0.8), (0.1, crank * 0.7), (0.45, rev)], 0.95), -5
    d = 0.32
    spin = lp(osc(sweep(170, 48, d), d, "saw"), 1200) * decay(d, 0.12, 0.005)
    s["key_off"] = seq([(0, click), (0.02, spin * 0.8)], d + 0.03), -8
    return s


def kart_engine():
    """1 s seamless loop: a buzzy toy-kart electric motor (pitch is raised with speed in the game)."""
    d = 1.0
    t = times(d)
    f0 = 82.0                                   # integer cycles per loop, as are all the rates below
    n = len(t)
    # Filters start from silence: filter two periods and keep the second (steady state), so the loop is seamless.
    buzz = lp(osc(f0, 2 * d, "square", pw=0.3) + 0.6 * osc(f0 * 2, 2 * d, "saw"), 1300, 1.2)[n:2 * n]
    whine = 0.22 * osc(f0 * 8, d) + 0.1 * osc(f0 * 12, d)
    putt = 0.8 + 0.2 * np.sin(2 * np.pi * 12 * t)
    hiss = periodic_noise(d, rng, 1800, 5000) * 0.05
    return (buzz * 0.7 + whine) * putt + hiss


def kart_skid():
    d = 1.0
    t = times(d)
    squeal_f = 1750 + 70 * np.sin(2 * np.pi * 6 * t)     # integral over the loop is an integer number of cycles
    squeal = osc(squeal_f, d) * 0.35 + osc(squeal_f * 1.5, d) * 0.12
    rub = periodic_noise(d, rng, 1200, 4500) * 0.6
    amp = 0.85 + 0.15 * np.sin(2 * np.pi * 9 * t)
    return (squeal + rub) * amp


# =============================================================================================== write
def write_wav(name, x, peak_db):
    path = os.path.join(OUT, "Sfx", name + ".wav")
    x = fade_tail(np.asarray(x, float), 0.008)
    sf.write(path, normalize(x, peak_db).astype(np.float32), SR, subtype="PCM_16")
    return path


def write_ogg(path, x):
    # Written in small blocks: libsndfile's Vorbis encoder can crash on one big write.
    with sf.SoundFile(path, "w", SR, x.shape[1], format="OGG", subtype="VORBIS", compression_level=0.35) as f:
        for i in range(0, len(x), 4096):
            f.write(x[i:i + 4096].astype(np.float32))


def main():
    os.makedirs(os.path.join(OUT, "Sfx"), exist_ok=True)
    os.makedirs(os.path.join(OUT, "Music"), exist_ok=True)
    for name, (x, peak) in sfx().items():
        write_wav(name, x, peak)
        print(f"sfx   {name:18s} {len(x) / SR:5.2f} s")
    for name, make, peak in (("kart_engine", kart_engine, -3), ("kart_skid", kart_skid, -4)):
        x = make()
        sf.write(os.path.join(OUT, "Sfx", name + ".wav"), normalize(x, peak).astype(np.float32), SR, subtype="PCM_16")
        print(f"loop  {name:18s} {len(x) / SR:5.2f} s")
    for name, make in (("music_menu", make_menu_music), ("music_drive", make_drive_music)):
        x = make()
        write_ogg(os.path.join(OUT, "Music", name + ".ogg"), x)
        print(f"music {name:18s} {len(x) / SR:5.2f} s")


if __name__ == "__main__":
    main()
