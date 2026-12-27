"""Calculates EncoderTables.bin from the source code of libvorbis with aoTuV beta 6.03, and copies the filter table of
libsamplerate's medium sinc converter to Resampler.bin.

usage: python generate_tables.py <aotuv folder> <libsamplerate folder> <output folder>
Needs Windows. Sources: https://github.com/AO-Yumi/vorbis_aotuv, tag beta6.03-2020, and
https://github.com/libsndfile/libsamplerate, tag 0.2.2. No other input is used and nothing is built.

The functions follow mdct_init in mdct.c and _ve_envelope_init in envelope.c. The order of the operations and the rounding to float (f32) are the ones of
the C code, because the encoder needs every bit. The factors of the MDCT need the sinf and cosf of the Windows C
runtime; correctly rounded values differ in 5 of 2560 places.

File layout: per table a name (length byte + ASCII), 'f' or 'i', an int32 count and 32-bit little-endian values.
"""
import ctypes
import math
import re
import struct
import sys
from pathlib import Path

LIB = Path(sys.argv[1]) / "lib"
PI = struct.unpack("<f", struct.pack("<f", 3.1415926536))[0]  # os.h defines M_PI as a float


def f32(x):
    return struct.unpack("<f", struct.pack("<f", x))[0]


def runtime_function(name):
    function = getattr(ctypes.CDLL("ucrtbase.dll"), name)
    function.argtypes, function.restype = [ctypes.c_float], ctypes.c_float
    return function


sinf, cosf = runtime_function("sinf"), runtime_function("cosf")


# --- reading the C tables -------------------------------------------------------------------------------------------

def c_table(file, name):
    """The nested lists of a static table."""
    text = (LIB / file).read_text(encoding="latin-1")
    text = re.sub(r"/\*.*?\*/", " ", text, flags=re.S)
    text = re.sub(r"//[^\n]*", " ", text)
    body = text[re.search(r"\b%s\s*(\[\w*\]\s*)*=\s*" % name, text).end():]
    root = [[]]
    for token in re.finditer(r"[{}]|[-+]?(?:\d+\.?\d*|\.\d+)(?:[eE][-+]?\d+)?[fF]?", body):
        t = token.group()
        if t == "{":
            root.append([])
        elif t == "}":
            done = root.pop()
            root[-1].append(done)
            if len(root) == 1:
                return done
        else:
            root[-1].append(float(t.rstrip("fF")))
    raise ValueError(name)


# --- mdct.c, envelope.c ---------------------------------------------------------------------------------------------

def mdct_factors(n):
    out = [0.0] * (n + n // 4)
    for i in range(n // 4):
        out[2 * i] = cosf(f32(f32(PI / n) * (4 * i)))
        out[2 * i + 1] = -sinf(f32(f32(PI / n) * (4 * i)))
        out[n // 2 + 2 * i] = cosf(f32(f32(PI / (2 * n)) * (2 * i + 1)))
        out[n // 2 + 2 * i + 1] = sinf(f32(f32(PI / (2 * n)) * (2 * i + 1)))
    for i in range(n // 8):
        out[n + 2 * i] = cosf(f32(f32(PI / n) * (4 * i + 2))) * 0.5
        out[n + 2 * i + 1] = -sinf(f32(f32(PI / n) * (4 * i + 2))) * 0.5
    return [f32(v) for v in out]


def transient_window():
    values = [f32(math.sin(i / 127.0 * PI)) for i in range(128)]
    return [f32(v * v) for v in values]


def transient_weights():
    counts = c_table("envelope.c", "band_end")
    return [f32(math.sin((i + 0.5) / n * PI)) for n in map(int, counts) for i in range(n)]


def main():
    tables = [("MdctTrig%d" % n, "f", mdct_factors(n)) for n in (128, 256, 2048)]
    tables += [("Window%d" % n, "f", [f32(v) for v in c_table("window.c", "vwin%d" % n)]) for n in (256, 2048)]
    tables += [("TransientWindow", "f", transient_window()), ("TransientBandWeights", "f", transient_weights())]

    folder = Path(sys.argv[3])
    filter_text = (Path(sys.argv[2]) / "src/mid_qual_coeffs.h").read_text(encoding="latin-1")
    coefficients = [float(v) for v in re.findall(r"-?\d\.\d+e[-+]\d+", filter_text)]
    (folder / "Resampler.bin").write_bytes(struct.pack("<%df" % len(coefficients), *coefficients))
    with open(folder / "EncoderTables.bin", "wb") as out:
        for name, kind, values in tables:
            out.write(bytes([len(name)]) + name.encode() + kind.encode() + struct.pack("<i", len(values)))
            out.write(struct.pack("<%d%s" % (len(values), kind), *values))


main()
