# SPDX-License-Identifier: GPL-3.0-only
"""Create disposable numeric test vectors, never sent to a playback device."""
from __future__ import annotations

import io
import json
import struct
import subprocess
import sys
import tempfile
from pathlib import Path

HERE = Path(__file__).resolve().parent
WORK = HERE.parents[1] / ".work"

import numpy as np
import soundfile as sf
import soxr

OUTPUT = WORK / "sourcecheck-fixtures"
SECONDS = 10
DSD_RATE = 44100 * 128
SEED = 128096


def spectrum(x, rate):
    """Median bin energy in test bands, normalised to the mid-band."""
    x = x[:rate * 4, 0]
    n = min(len(x), rate // 2)
    windows = x[:len(x) // n * n].reshape(-1, n)
    power = np.mean(np.abs(np.fft.rfft(windows * np.hanning(n))) ** 2, axis=0)
    freq = np.fft.rfftfreq(n, 1 / rate)
    ref = np.median(power[(freq > 3100) & (freq < 11000)])
    return {str(k): round(float(10 * np.log10((np.median(power[np.abs(freq - k * 1000) < 300])
                                               + 1e-25) / (ref + 1e-25))), 1)
            for k in [15, 18, 20, 21, 22, 23, 24, 26, 30, 40] if k * 1000 + 300 < rate/2}


def dsd_mono(channel, rate):
    """Bandlimited interpolation then second-order sigma delta. Bound memory by streaming."""
    rs = soxr.ResampleStream(rate, DSD_RATE, 1, dtype="float32", quality="VHQ")
    step = rate // 4
    with tempfile.TemporaryFile(dir=OUTPUT) as out:
        with subprocess.Popen(["node", str(HERE / "modulator.cjs")],
                              stdin=subprocess.PIPE, stdout=out) as proc:
            for i in range(0, len(channel), step):
                data = channel[i:i + step].astype("float32")
                block = rs.resample_chunk(data, last=i + step >= len(channel))
                proc.stdin.write(block.astype("<f4", copy=False).tobytes())
            proc.stdin.close()
            if proc.wait():
                raise RuntimeError("Modulator process failed")
        out.seek(0)
        packed = np.frombuffer(out.read(), dtype=np.uint8)
    assert len(packed) * 8 == DSD_RATE * SECONDS
    return packed


def dsf(path, channels, order):
    nblocks = (DSD_RATE * SECONDS + 32767) // 32768
    length = nblocks * 4096 * 2
    payload = np.zeros((nblocks, 2, 4096), np.uint8)
    reverse = np.packbits(np.unpackbits(np.arange(256, dtype=np.uint8)[:, None],
                                        axis=1)[:, ::-1], axis=1).ravel()
    for i, bits in enumerate(channels):
        payload[:, i, :].flat[:len(bits)] = reverse[bits] if order == 8 else bits
    with path.open("wb") as f:
        f.write(struct.pack("<4sQQQ", b"DSD ", 28, 92 + length, 0))
        f.write(struct.pack("<4sQ6IQII", b"fmt ", 52, 1, 0, 2, 2, DSD_RATE,
                            order, SECONDS * DSD_RATE, 4096, 0))
        f.write(struct.pack("<4sQ", b"data", 12 + length))
        f.write(payload.tobytes())
    # Re-read from disk, independently of the Phonograph decoder. Anti-alias
    # before decimation to avoid folding the shaped noise into the pass band.
    blocks = np.fromfile(path, dtype="u1", offset=92).reshape(-1, 2, 4096)
    probes = []
    for ch in range(2):
        bits = np.unpackbits(blocks[:90, ch, :], bitorder="little" if order == 1 else "big")
        probes.append(soxr.resample(bits.astype("float64") * 2 - 1, DSD_RATE,
                                    176400, quality="VHQ")[512:-512])
    return np.column_stack(probes)


def main():
    OUTPUT.mkdir(parents=True, exist_ok=True)
    cases = []
    rng = np.random.default_rng(SEED)

    def record(name, **values):
        cases.append({"file": name, **values})
        print(name, values.get("bandsDb", ""), flush=True)

    def noise(rate):
        # Independent stereo channels. A varying envelope exercises time slices.
        env = np.sin(np.linspace(0, 7 * np.pi, rate * SECONDS)) ** 2
        return rng.standard_normal((len(env), 2)) * (0.025 + 0.043 * env[:, None])

    def wav(name, data, rate, role, note, *, padded=False, subtype="PCM_24",
            edge=None, original=None):
        path = OUTPUT / name
        assert np.max(np.abs(data)) < .95
        sf.write(path, data, rate, subtype=subtype)
        vec, decoded = sf.read(path, dtype="int32", always_2d=True)
        assert rate == decoded and vec.shape == data.shape
        used = np.any(vec != 0)
        if subtype == "PCM_24" and used:
            assert bool(np.all((vec & 0xff00) == 0)) == padded, name
        bands = spectrum(vec / 2147483648., rate) if used and role != "inconclusive" else {}
        if edge == 22050 or edge == 24000:
            assert bands["26"] < -75 and bands["18"] > -4
        elif role == "wide":
            assert abs(bands["30"]) < 4
        record(name, rate=rate, seconds=len(data) / rate, role=role, note=note,
               sourceRate=original, nominalEdgeHz=edge, padded=padded,
               subtype=subtype, bandsDb=bands)

    wide = noise(96000)
    s44, s48 = noise(44100), noise(48000)
    lifted = soxr.resample(s44, 44100, 96000, quality="VHQ")
    padded = np.round(wide * 32768) / 32768
    wav("wide96.wav", wide, 96000, "wide", "宽频对照，直接在 96 kHz 构造")
    wav("wide96flac.flac", wide, 96000, "wide", "相同宽带输入，FLAC 无损封装")
    wav("wide16p24.wav", padded, 96000, "padding", "16 位整数左移 8 位，未升频", padded=True)
    wav("wide16p24.flac", padded, 96000, "padding", "16 位整数左移 8 位，未升频", padded=True)
    wav("wide16dither.wav", padded + rng.triangular(-1, 0, 1, padded.shape) / 8388608,
        96000, "dither", "已量化到 16 位，再加 24 位末位三角抖动。不能断言恒零")
    wav("up441to96.wav", lifted, 96000, "upsample", "44.1→96，SoXR VHQ",
        edge=22050, original=44100)
    wav("up441to96padded.wav", np.round(lifted * 32768)/32768, 96000, "upsample",
        "44.1→96，升频后取整到 16 位并左移 8 位", edge=22050, original=44100, padded=True)
    wav("up48to192.wav", soxr.resample(s48, 48000, 192000, quality="VHQ"), 192000,
        "upsample", "48→192，SoXR VHQ", edge=24000, original=48000)
    f = np.fft.rfftfreq(len(wide), 1 / 96000)
    def shape(gain):
        return np.fft.irfft(np.fft.rfft(wide, axis=0) * gain[:, None], axis=0)
    wav("steepNative96.wav", shape(0.5 + 0.5*np.cos(np.pi*np.clip((f-21000)/1050,0,1))),
        96000, "lowpass", "同采样率人工低通反例，有明显边界但没有升频", edge=22050, original=96000)
    wav("rolloff96.wav", shape(1/(1+(f/8700)**6)), 96000, "rolloff",
        "同采样率自然渐降反例，未升频")
    wav("opposite96.wav", np.column_stack([wide[:,0], -wide[:,0]]), 96000,
        "wide", "左右声道反相。检测前混单声道会误判静音")
    wav("silence.wav", np.zeros_like(wide), 96000, "inconclusive", "全静音，不能声称补位")
    time = np.arange(len(wide))/96000
    wav("singleTone.wav", np.column_stack([.05*np.sin(2*np.pi*997*time)]*2), 96000,
        "inconclusive", "单一测试频点，仅能表明缺少宽带证据")
    wav("short96.wav", wide[:290], 96000, "inconclusive", "仅 290 帧，无法可靠判断")
    memory = io.BytesIO()
    sf.write(memory, s44, 44100, format="MP3", subtype="MPEG_LAYER_III",
             bitrate_mode="CONSTANT", compression_level=.7)
    memory.seek(0)
    decoded, mp_rate = sf.read(memory)
    assert mp_rate == 44100
    wav("mp3toWave.wav", decoded, mp_rate, "lossy", "MP3 经 libsndfile 解码到 WAV，未升频",
        original=mp_rate)
    wav("mp3to96.wav", soxr.resample(decoded, mp_rate, 96000, quality="VHQ"), 96000,
        "lossyUpsampled", "相同 MP3 解码后升至 96 kHz", original=mp_rate)

    for name, source, rate, order, note in [
        ("dsd128narrow.dsf", s44, 44100, 1, "44.1→DSD128，LSB 在前"),
        ("dsd128wide.dsf", noise(176400), 176400, 8, "176.4→DSD128，MSB 在前"),
    ]:
        channels = [dsd_mono(ch, rate) for ch in source.T]
        probe = dsf(OUTPUT / name, channels, order)
        bands = spectrum(probe, 176400)
        assert abs(bands["18"]) < 5
        assert bands["30"] < -26 if rate == 44100 else abs(bands["30"]) < 5
        record(name, role="dsdNarrow" if rate == 44100 else "dsdWide",
               note=note, rate=DSD_RATE, sourceRate=rate, seconds=SECONDS,
               bitOrder=order, bandsDb=bands)
    quiet = np.full(SECONDS*DSD_RATE//8, 0x69, dtype=np.uint8)
    probe = dsf(OUTPUT / "dsd128silent.dsf", [quiet]*2, 1)
    assert np.max(np.abs(probe)) < 1e-7
    record("dsd128silent.dsf", rate=DSD_RATE, seconds=SECONDS, role="inconclusive",
           note="平衡重复码，DSD 静音，不能推断来源")
    with (OUTPUT / "dsd128narrow.dsf").open("rb") as src:
        (OUTPUT / "truncated.dsf").write_bytes(src.read(512))
    record("truncated.dsf", role="invalid", note="DSF 数据区截断，预期拒绝处理")
    (OUTPUT / "truth.json").write_text(json.dumps({
        "seed": SEED, "numpy": np.__version__, "soxr": soxr.__version__,
        "libsndfile": sf.__libsndfile_version__, "cases": cases
    }, ensure_ascii=False, indent=2), encoding="utf-8")
    print(f"Verified {len(cases)} vectors.")

if __name__ == "__main__":
    main()
