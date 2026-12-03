"""Tiny numpy synthesiser used to make every sound and music track of AR Robot Battle.

Everything is generated from code (no samples), so the audio is original and can be re-made or tweaked by
editing make_game_audio.py and running it again.
"""
import numpy as np
from scipy import signal

SR = 44100


def n_of(seconds):
    return max(1, int(round(seconds * SR)))


def times(seconds):
    return np.arange(n_of(seconds)) / SR


def midi_hz(m):
    return 440.0 * 2.0 ** ((np.asarray(m, float) - 69.0) / 12.0)


# ----------------------------------------------------------------------------------------------- oscillators
def _freq_array(freq, n):
    f = np.asarray(freq, float)
    if f.ndim == 0:
        return np.full(n, float(f))
    if len(f) >= n:
        return f[:n]
    return np.concatenate([f, np.full(n - len(f), f[-1])])


def _polyblep(ph, dt):
    y = np.zeros_like(ph)
    m = ph < dt
    x = ph[m] / dt[m]
    y[m] = x + x - x * x - 1.0
    m = ph > 1.0 - dt
    x = (ph[m] - 1.0) / dt[m]
    y[m] = x * x + x + x + 1.0
    return y


def osc(freq, seconds, shape="sine", pw=0.5, phase=0.0):
    """Band-limited (polyBLEP) oscillator. freq may be a scalar or a per-sample array (sweeps, vibrato)."""
    n = n_of(seconds)
    f = _freq_array(freq, n)
    dt = np.clip(np.abs(f) / SR, 1e-9, 0.5)
    ph = (phase + np.cumsum(f) / SR) % 1.0
    if shape == "sine":
        return np.sin(2 * np.pi * ph)
    if shape == "tri":
        return 1.0 - 4.0 * np.abs(ph - 0.5)
    if shape == "saw":
        return 2.0 * ph - 1.0 - _polyblep(ph, dt)
    if shape == "square":
        y = np.where(ph < pw, 1.0, -1.0)
        return y + _polyblep(ph, dt) - _polyblep((ph + 1.0 - pw) % 1.0, dt)
    raise ValueError(shape)


def fm(freq, seconds, ratio, index, index_env=None):
    """Two-operator FM (bells, electric piano, metal)."""
    n = n_of(seconds)
    f = _freq_array(freq, n)
    mod_ph = np.cumsum(f * ratio) / SR
    idx = index if index_env is None else index * index_env[:n]
    car_ph = np.cumsum(f) / SR
    return np.sin(2 * np.pi * car_ph + idx * np.sin(2 * np.pi * mod_ph))


def noise(seconds, rng):
    return rng.uniform(-1, 1, n_of(seconds))


def periodic_noise(seconds, rng, lo=20.0, hi=20000.0):
    """Noise that loops seamlessly (random phases on an exact FFT grid), band-limited to lo..hi Hz."""
    n = n_of(seconds)
    spec = np.zeros(n // 2 + 1, complex)
    freqs = np.fft.rfftfreq(n, 1 / SR)
    band = (freqs >= lo) & (freqs <= hi)
    spec[band] = np.exp(2j * np.pi * rng.random(band.sum()))
    y = np.fft.irfft(spec, n)
    return y / (np.max(np.abs(y)) + 1e-12)


# ----------------------------------------------------------------------------------------------- envelopes
def adsr(seconds_total, gate, a=0.005, d=0.1, s=0.6, r=0.1):
    """Linear attack, exponential decay to sustain while the gate is held, exponential release after."""
    t = times(seconds_total)
    e = np.empty_like(t)
    att = t < a
    e[att] = t[att] / max(a, 1e-6)
    dec = ~att
    e[dec] = s + (1 - s) * np.exp(-(t[dec] - a) / max(d, 1e-6))
    after = t >= gate
    if np.any(after):
        g = e[np.argmax(after)]
        e[after] = g * np.exp(-(t[after] - gate) / max(r, 1e-6))
    return e


def decay(seconds, tau, attack=0.002):
    t = times(seconds)
    return np.minimum(1.0, t / max(attack, 1e-6)) * np.exp(-t / tau)


def fade_tail(x, seconds=0.01):
    n = min(len(x), n_of(seconds))
    x = x.copy()
    x[-n:] *= np.linspace(1, 0, n)
    return x


def sweep(f0, f1, seconds, curve="exp"):
    t = np.linspace(0, 1, n_of(seconds))
    if curve == "exp":
        return f0 * (f1 / f0) ** t
    return f0 + (f1 - f0) * t


# ----------------------------------------------------------------------------------------------- filters
def _biquad(kind, fc, q, gain_db=0.0):
    fc = float(np.clip(fc, 10.0, SR * 0.45))
    w = 2 * np.pi * fc / SR
    cw, sw = np.cos(w), np.sin(w)
    al = sw / (2 * q)
    if kind == "lp":
        b = [(1 - cw) / 2, 1 - cw, (1 - cw) / 2]
        a = [1 + al, -2 * cw, 1 - al]
    elif kind == "hp":
        b = [(1 + cw) / 2, -(1 + cw), (1 + cw) / 2]
        a = [1 + al, -2 * cw, 1 - al]
    elif kind == "bp":
        b = [al, 0, -al]
        a = [1 + al, -2 * cw, 1 - al]
    elif kind == "peak":
        A = 10 ** (gain_db / 40)
        b = [1 + al * A, -2 * cw, 1 - al * A]
        a = [1 + al / A, -2 * cw, 1 - al / A]
    else:
        raise ValueError(kind)
    b = np.array(b) / a[0]
    a = np.array(a) / a[0]
    return b, a


def filt(x, kind, fc, q=0.707, gain_db=0.0):
    """Biquad filter; fc may be a per-sample array (filter sweeps, processed in 64-sample blocks)."""
    fc_arr = np.asarray(fc, float)
    if fc_arr.ndim == 0:
        b, a = _biquad(kind, float(fc_arr), q, gain_db)
        return signal.lfilter(b, a, x)
    fc_arr = _freq_array(fc_arr, len(x))
    y = np.empty_like(x)
    zi = np.zeros(2)
    for i in range(0, len(x), 64):
        b, a = _biquad(kind, fc_arr[i], q, gain_db)
        y[i:i + 64], zi = signal.lfilter(b, a, x[i:i + 64], zi=zi)
    return y


def lp(x, fc, q=0.707):
    return filt(x, "lp", fc, q)


def hp(x, fc, q=0.707):
    return filt(x, "hp", fc, q)


def bp(x, fc, q=1.0):
    return filt(x, "bp", fc, q)


# ----------------------------------------------------------------------------------------------- effects
def reverb_ir(seconds, rng, damp_hz=5000.0, predelay=0.012):
    """Stereo room impulse response: decaying noise, darker as it fades."""
    n = n_of(seconds)
    t = np.arange(n) / SR
    env = np.exp(-6.9 * t / seconds)                     # -60 dB at the end
    ir = []
    for _ in range(2):
        x = rng.standard_normal(n) * env
        x = lp(x, damp_hz) * 0.6 + lp(x, damp_hz * 0.35) * 0.4
        x = np.concatenate([np.zeros(n_of(predelay)), x])
        ir.append(x / np.sqrt(np.sum(x * x)))
    return np.stack(ir, 1)


def convolve_stereo(x, ir):
    """x: (n,) or (n, 2); ir: (m, 2). Returns (n + m - 1, 2)."""
    if x.ndim == 1:
        x = np.stack([x, x], 1)
    return np.stack([signal.fftconvolve(x[:, c], ir[:, c]) for c in range(2)], 1)


def delay_pingpong(x, seconds, feedback=0.35, repeats=6, damp=3000.0):
    """x: (n, 2). Returns a longer buffer with ping-pong echoes added."""
    d = n_of(seconds)
    out = np.zeros((len(x) + d * repeats, 2))
    out[:len(x)] += x
    mono = x.mean(1)
    g = 1.0
    for k in range(1, repeats + 1):
        g *= feedback
        mono = lp(mono, damp)
        ch = k % 2
        out[d * k:d * k + len(mono), ch] += mono * g
    return out


def pan(x, p):
    """Constant-power pan, p in -1 (left) .. 1 (right). x mono -> (n, 2)."""
    a = (p + 1) * np.pi / 4
    return np.stack([x * np.cos(a), x * np.sin(a)], 1)


def soft_clip(x, drive=1.0):
    return np.tanh(x * drive) / np.tanh(drive)


def normalize(x, peak_db=-1.0):
    peak = np.max(np.abs(x)) + 1e-12
    return x * (10 ** (peak_db / 20) / peak)


def mix_into(buf, x, start):
    """Adds x into buf at sample offset start (clipped to the buffer)."""
    if start >= len(buf):
        return
    end = min(len(buf), start + len(x))
    buf[start:end] += x[:end - start]
