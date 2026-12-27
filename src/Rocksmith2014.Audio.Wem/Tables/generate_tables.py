"""Calculates EncoderTables.bin and Setup.bin from the source code of libvorbis with aoTuV beta 6.03, and copies the
filter table of libsamplerate's medium sinc converter to Resampler.bin.

usage: python generate_tables.py <aotuv folder> <packed_codebooks_aoTuV_603.bin> <libsamplerate folder> <output folder>
Needs Windows. Sources: https://github.com/AO-Yumi/vorbis_aotuv, tag beta6.03-2020, and
https://github.com/libsndfile/libsamplerate, tag 0.2.2. No other input is used and nothing is built.

The functions follow _vp_psy_init and setup_tone_curves in psy.c, the *_setup functions in vorbisenc.c, mdct_init
in mdct.c and _ve_envelope_init in envelope.c for 48 kHz stereo and QUALITY. The order of the operations and the
rounding to float (f32) are the ones of the C code, because the encoder needs every bit. The factors of the MDCT need
the sinf and cosf of the Windows C runtime; correctly rounded values differ in 5 of 2560 places.

One rule is not the one of the source: see lowest_curve.

File layout: per table a name (length byte + ASCII), 'f' or 'i', an int32 count and 32-bit little-endian values.
"""
import ctypes
import math
import re
import struct
import sys
from pathlib import Path

RATE = 48000
QUALITY = 0.4
P_BANDS, P_LEVELS, P_LEVEL_0, EHMER_MAX, EHMER_OFFSET, MAX_ATH = 17, 8, 30.0, 56, 16, 88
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


def flat(x):
    return [z for y in x for z in flat(y)] if isinstance(x, list) else [x]


# --- scales.h -------------------------------------------------------------------------------------------------------

def to_bark(n):
    square = f32(f32(n * n) * f32(1.85e-8))
    return f32(13.1) * math.atan(f32(f32(0.00074) * n)) + f32(2.24) * math.atan(square) + f32(f32(1e-4) * n)


def to_oc(n):
    return math.log(n) * f32(1.442695) - f32(5.965784)


def from_oc(o):
    return math.exp((o + f32(5.965784)) * f32(0.693147))


# --- vorbisenc.c ----------------------------------------------------------------------------------------------------

def base_setting():
    """get_setup_template for a quality, with the small amount vorbis_encode_setup_vbr adds to it."""
    quality = f32(QUALITY) + 0.0000001  # not rounded to a float: Wwise 2013.2 did that, 2021 does not
    steps = c_table("modes/setup_44.h", "quality_mapping_44")
    j = next(j for j in range(len(steps) - 1) if steps[j] <= quality < steps[j + 1])
    low, high = f32(steps[j]), f32(steps[j + 1])
    return f32(j + (quality - low) / (high - low))  # this one is a float in Wwise 2021


BASE = base_setting()
STEP, PART = int(BASE), BASE - int(BASE)


def between(a, b, part=None):
    part = PART if part is None else part
    return f32(a * (1.0 - part) + b * part)


def compand(long_block):
    mapping = c_table("modes/setup_44.h", "_psy_compand_%s_mapping" % ("long" if long_block else "short"))
    position = mapping[STEP] * (1.0 - PART) + mapping[STEP + 1] * PART
    step = int(position)
    part = position - step
    if part == 0 and step > 0:
        step, part = step - 1, 1.0
    curves = c_table("modes/psych_44.h", "_psy_compand_44")
    low, high = flat(curves[step]), flat(curves[step + 1])
    return [between(a, b, part) for a, b in zip(low, high)]


def noise_bias(kind):
    table = c_table("modes/psych_44.h", "_psy_noisebias_" + kind)
    # only the middle curve is used without bit rate management
    low, high = table[STEP][0][1], table[STEP + 1][0][1]
    curve = [between(a, b) for a, b in zip(low, high)]
    minimum = f32(curve[0] + 6)
    return [max(v, minimum) for v in curve]


def tone_attenuation(long_block):
    name = "_vp_tonemask_adj_" + ("longblock" if long_block else "otherblock")
    table = c_table("modes/psych_44.h", name)
    return [between(a, b) for a, b in zip(flat(table[STEP]), flat(table[STEP + 1]))]


# --- psy.c ----------------------------------------------------------------------------------------------------------

ATH = c_table("masking.h", "ATH")
TONE_MASKS = c_table("masking.h", "tonemasks")


def hearing_threshold(n):
    out = [0.0] * n
    j = 0
    for i in range(MAX_ATH - 1):
        end = round(from_oc((i + 1) * 0.125 - 2.0) * 2 * n / RATE)
        base = ATH[i]
        if j < end:
            delta = f32(f32(ATH[i + 1] - base) / (end - j))
            while j < end and j < n:
                out[j] = f32(base + 100.0)
                base = f32(base + delta)
                j += 1
    if j < n:
        value, step = out[j - 1], f32(out[j - 1] - out[j - 2])
        for i in range(j, n):
            out[i] = value
            value = f32(value + step)
    return out


def noise_ranges(n, guard):
    low_min, high_min, fixed = (int(x) for x in guard)
    width_low = width_high = f32(0.5)
    hz = RATE // (2 * n)
    out = []
    low, high = -99, 1
    for i in range(n):
        bark = f32(to_bark(hz * i))
        while low + low_min < i and to_bark(hz * low) < f32(bark - width_low):
            low += 1
        while high <= n and (high < i + high_min or to_bark(hz * high) < f32(bark + width_high)):
            high += 1
        out.append(((low - 1) << 16) + (high - 1))
    return out


def octaves(n):
    return [int(to_oc((i + 0.25) * 0.5 * RATE / n) * 64 + 0.5) for i in range(n)]


def per_bin(n, curve):
    out = []
    for i in range(n):
        half = min(max(f32(to_oc((i + 0.5) * RATE / (2.0 * n)) * 2.0), 0.0), P_BANDS - 1)
        step = int(half)
        part = f32(half - step)
        following = curve[step + 1] if step + 1 < len(curve) else 0.0
        # the second product is one of two floats and is rounded, the first one is calculated in double
        out.append(f32(curve[step] * (1.0 - part) + f32(following * part)))
    return out


def lowest_curve(first, bin_hz):
    """The source rounds up (ceil). Wwise's curves (580 values in bands 4 to 7 of the short block and band 1 of the
    long one) only come out with rounding to the nearest whole number."""
    return round(to_oc(f32(f32(first * bin_hz) + 1)) * 2)


def tone_curves(n, attenuation, boost, decay):
    bin_hz = f32(RATE * 0.5 / n)
    work = []
    for i in range(P_BANDS):
        ath = [min(ATH[min(j + k + i * 4, MAX_ATH - 1)] for k in range(4)) for j in range(EHMER_MAX)]
        source = [TONE_MASKS[i][max(j - 2, 0)] for j in range(P_LEVELS)]
        curves, limits = [], []
        for j in range(P_LEVELS):
            curve = []
            for k in range(EHMER_MAX):
                adjust = f32(boost + f32(abs(EHMER_OFFSET - k) * decay))
                if (adjust < 0 and boost > 0) or (adjust > 0 and boost < 0):
                    adjust = 0.0
                curve.append(f32(source[j][k] + adjust))
            add = f32(attenuation[i] + 100.0 - max(j, 2) * 10.0 - P_LEVEL_0)
            curve = [f32(v + add) for v in curve]
            add = f32(100.0 - j * 10.0 - P_LEVEL_0)
            curves.append(curve)
            limits.append([max(f32(a + add), v) for a, v in zip(ath, curve)])
        for j in range(1, P_LEVELS):
            limits[j] = [min(a, b) for a, b in zip(limits[j], limits[j - 1])]
            curves[j] = [min(a, b) for a, b in zip(curves[j], limits[j])]
        work.append(curves)

    def limit(value):
        return min(max(int(value), 0), n)

    out = []
    for i in range(P_BANDS):
        first = math.floor(from_oc(i * 0.5) / bin_hz)
        low = max(min(lowest_curve(first, bin_hz), i), 0)
        high = min(math.floor(to_oc(f32((first + 1) * bin_hz)) * 2), P_BANDS - 1)
        sources = [(k, k) for k in range(low, high + 1)]
        if i + 1 < P_BANDS:
            sources.append((i + 1, i))
        for m in range(P_LEVELS):
            lowest = [999.0] * n
            for k, place in sources:
                at = 0
                for j in range(EHMER_MAX):
                    start = limit(from_oc(j * 0.125 + place * 0.5 - 2.0625) / bin_hz)
                    end = limit(from_oc(j * 0.125 + place * 0.5 - 1.9375) / bin_hz + 1)
                    at = min(at, start)
                    while at < end:
                        lowest[at] = min(lowest[at], work[k][m][j])
                        at += 1
                for at in range(at, n):
                    lowest[at] = min(lowest[at], work[k][m][EHMER_MAX - 1])
            values = []
            for j in range(EHMER_MAX):
                at = int(from_oc(j * 0.125 + i * 0.5 - 2.0) / bin_hz)
                values.append(lowest[at] if at < n else -999.0)
            begin = next((j for j in range(EHMER_OFFSET) if values[j] > -200), EHMER_OFFSET)
            end = next((j for j in range(EHMER_MAX - 1, EHMER_OFFSET + 1, -1) if values[j] > -200), EHMER_OFFSET + 1)
            out += [float(begin), float(end)] + values
    return out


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


# --- the setup packet -----------------------------------------------------------------------------------------------

class Bits:
    """Least significant bit first, as everywhere in Vorbis."""

    def __init__(self, data=b"", at=0):
        self.value, self.count = int.from_bytes(data[at:at + 8192], "little"), 0

    def read(self, count):
        value = self.value >> self.count & ((1 << count) - 1)
        self.count += count
        return value

    def write(self, value, count):
        self.value |= value << self.count
        self.count += count


def packed_codebooks():
    """The numbered codebooks of Wwise, as dimensions, code lengths and quantization."""
    data = Path(sys.argv[2]).read_bytes()
    table = struct.unpack_from("<i", data, len(data) - 4)[0]
    out = []
    for offset in struct.unpack_from("<%di" % ((len(data) - table) // 4 - 1), data, table):
        r = Bits(data, offset)
        dimensions, entries = r.read(4), r.read(14)
        lengths = []
        if r.read(1):
            length = r.read(5) + 1
            while len(lengths) < entries:
                lengths += [length] * r.read((entries - len(lengths)).bit_length())
                length += 1
        else:
            size, sparse = r.read(3), r.read(1)
            lengths = [r.read(size) + 1 if not sparse or r.read(1) else 0 for _ in range(entries)]
        quantization = ()
        if r.read(1):
            minimum, delta, size, sequence = r.read(32), r.read(32), r.read(4) + 1, r.read(1)
            steps = next(s for s in range(1, entries + 2) if (s + 1) ** dimensions > entries)
            quantization = (minimum, delta, size, sequence, *(r.read(size) for _ in range(steps)))
        out.append((dimensions, lengths, quantization))
    return out


def source_codebook(file, name):
    text = (LIB / file).read_text(encoding="latin-1")
    fields = re.search(r"static_codebook %s = \{(.*?)\};" % name, text, re.S).group(1)
    fields = [x.strip() for x in fields.split(",")]
    lengths = c_table(file, fields[2].split("*)")[1])
    kind, minimum, delta, size, sequence = (int(x) for x in fields[3:8])
    quantization = (minimum & 0xFFFFFFFF, delta, size, sequence, *c_table(file, fields[8].split("*)")[1])) if kind else ()
    return int(fields[0]), lengths, quantization


def names(file, table):
    text = re.sub(r"/\*.*?\*/|//[^\n]*", " ", (LIB / file).read_text(encoding="latin-1"), flags=re.S)
    body = re.search(r"\b%s\s*(\[\w*\]\s*)*=\s*(.*?);" % table, text, re.S).group(2)
    return body


def setup_packet():
    """vorbis_encode_floor_setup, vorbis_encode_residue_setup and _vorbis_pack_books, in the short form of Wwise."""
    library = packed_codebooks()
    books = []

    def number(file, name):
        """Position of a book in the stream; the same book is only listed once."""
        if (file, name) not in books:
            books.append((file, name))
        return books.index((file, name))

    body = Bits()
    body.write(1, 6)  # two floors
    for block, long_block in enumerate((False, True)):
        index = int(c_table("modes/setup_44.h", "_floor_mapping_44" + "ab"[long_block])[STEP])
        partitions, classes, dimensions, subs, masters, sub_books, multiplier, posts = c_table("modes/floor_all.h", "_floor")[index][:8]
        list_name = re.findall(r"_floor_\w+_books", names("modes/floor_all.h", "_floor_books"))[index]
        first = len(books)
        for name in re.findall(r"&(\w+)", names("modes/floor_all.h", list_name)):
            number("books/floor/floor_books.h", name)
        body.write(int(partitions), 5)
        for c in classes:
            body.write(int(c), 4)
        for c in range(int(max(classes)) + 1):
            body.write(int(dimensions[c]) - 1, 3)
            body.write(int(subs[c]), 2)
            if subs[c]:
                body.write(int(masters[c]) + first, 8)
            for book in sub_books[c][:1 << int(subs[c])]:
                body.write(int(book) + first + 1 if book >= 0 else 0, 8)
        body.write(int(multiplier) - 1, 2)
        size = int(posts[1] - 1).bit_length()
        body.write(size, 4)
        for post in posts[2:]:
            body.write(int(post), size)

    body.write(1, 6)  # two residues
    template = re.search(r"\{\s*_map_nominal,\s*(\w+)\s*\}", names("modes/residue_44.h", "_mapres_template_44_stereo").split("},")[STEP] + "}").group(1)
    lowpass = c_table("modes/psych_44.h", "_psy_lowpass_44")
    lowpass = lowpass[STEP] * (1.0 - PART) + lowpass[STEP + 1] * PART
    entries = re.findall(r"\{\s*(\d+)\s*,\s*(\d+)\s*,\s*(\d+)\s*,\s*&(\w+)\s*,\s*&(\w+)\s*,\s*&\w+\s*,\s*&(\w+)", names("modes/residue_44.h", template))
    file = "books/coupled/res_books_stereo.h"
    for bins, (kind, _, grouping, residue, class_book, stage_books) in zip((128, 1024), entries):
        grouping = int(grouping)
        count = int(c_table("modes/residue_44.h", residue)[3])
        rows = [[b.strip() for b in row.split(",")] for row in re.findall(r"\{([^{}]*)\}", names("modes/residue_44.h", stage_books))]
        end = min(int(lowpass * 1000.0 / (RATE / 2) * bins * 2 / grouping + 0.9) * grouping, bins * 2 // grouping * grouping)
        body.write(int(kind), 2)
        body.write(0, 24)
        body.write(end, 24)
        body.write(grouping - 1, 24)
        body.write(count - 1, 6)
        body.write(number(file, class_book), 8)
        for row in rows[:count]:
            stages = sum(1 << k for k, b in enumerate(row) if b.startswith("&"))
            body.write(stages, 3)
            body.write(stages >> 3 != 0, 1)
            if stages >> 3:
                body.write(stages >> 3, 5)
        for row in rows[:count]:
            for b in row:
                if b.startswith("&"):
                    body.write(number(file, b[1:]), 8)

    body.write(1, 6)  # two mappings: one coupled pair, floor and residue of the same number
    for block in range(2):
        body.write(0, 1)
        body.write(1, 1)
        body.write(0, 8)
        body.write(0, 1)
        body.write(1, 1)
        body.write(0, 2 + 8)
        body.write(block, 8)
        body.write(block, 8)
    body.write(1, 6)  # two modes: short and long block
    for block in range(2):
        body.write(block, 1)
        body.write(block, 8)

    packet = Bits()
    packet.write(len(books) - 1, 8)
    contents = [source_codebook(*book) for book in books]
    numbers = [[i for i, other in enumerate(library) if other == content] for content in contents]
    # The residue books of one quality lie next to each other. Some exist again for another quality, so the ones
    # near the last book of the packet (the class book of the long block, which exists once) are taken.
    for found in numbers:
        packet.write(min(found, key=lambda i: abs(i - numbers[-1][0])), 10)
    packet.write(body.value, body.count)
    return packet.value.to_bytes((packet.count + 7) // 8, "little")


def main():
    attenuation = c_table("modes/psych_44.h", "_psy_tone_masteratt_44")
    boost = between(attenuation[STEP][1], attenuation[STEP + 1][1])
    decay = between(attenuation[STEP][2], attenuation[STEP + 1][2])
    guards = c_table("modes/psych_44.h", "_psy_noiseguards_44")
    peak_limit = c_table("psy.c", "ntfix_offset")

    tables = [("MdctTrig%d" % n, "f", mdct_factors(n)) for n in (128, 256, 2048)]
    tables += [("Window%d" % n, "f", [f32(v) for v in c_table("window.c", "vwin%d" % n)]) for n in (256, 2048)]
    tables += [
        ("TransientWindow", "f", transient_window()),
        ("TransientBandWeights", "f", transient_weights()),
    ]
    for size, n, kinds in (("Short", 128, ("impulse", "padding")), ("Long", 1024, ("trans", "long"))):
        is_long = n > 128
        tables += [
            (size + "Ath", "f", hearing_threshold(n)),
            (size + "Octave", "i", octaves(n)),
            (size + "ToneCurves", "f", tone_curves(n, tone_attenuation(is_long), boost, decay)),
            (size + "Bark", "i", noise_ranges(n, guards[2 if is_long else 0])),
            (size + "NoiseCompand", "f", compand(is_long)),
            (size + "PeakCap", "f", per_bin(n, peak_limit)),
            (size + "NoiseOffset0", "f", per_bin(n, noise_bias(kinds[0]))),
            (size + "NoiseOffset1", "f", per_bin(n, noise_bias(kinds[1]))),
        ]

    folder = Path(sys.argv[4])
    filter_text = (Path(sys.argv[3]) / "src/mid_qual_coeffs.h").read_text(encoding="latin-1")
    coefficients = [float(v) for v in re.findall(r"-?\d\.\d+e[-+]\d+", filter_text)]
    (folder / "Resampler.bin").write_bytes(struct.pack("<%df" % len(coefficients), *coefficients))
    (folder / "Setup.bin").write_bytes(setup_packet())
    with open(folder / "EncoderTables.bin", "wb") as out:
        for name, kind, values in tables:
            out.write(bytes([len(name)]) + name.encode() + kind.encode() + struct.pack("<i", len(values)))
            out.write(struct.pack("<%d%s" % (len(values), kind), *values))


main()
