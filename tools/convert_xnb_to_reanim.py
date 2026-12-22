#!/usr/bin/env python3
"""Convert PvZ1 reanimation XNB files to editable raw .reanim XML.

Only Python 3 standard library is required. No game or .NET runtime is needed.

Examples:
    python tools/convert_xnb_to_reanim.py Content/reanim/Zombie.xnb
    python tools/convert_xnb_to_reanim.py Content/reanim/Zombie.xnb -o work/Zombie.reanim
    python tools/convert_xnb_to_reanim.py Content/reanim -o work/reanim --force

Output is the community PopStudio-style raw XML accepted by
ModLegacyReanim.Parse and by ResourcePackManager under
assets/pvz/reanim/<NAME>.reanim. Existing files are never overwritten
without --force.
"""

import argparse
import math
import os
import struct
import sys
from dataclasses import dataclass
from pathlib import Path
from typing import List, Optional, Sequence, Tuple


DEFAULT_NUMERIC = (0.0, 0.0, 0.0, 0.0, 1.0, 1.0, 0.0, 1.0)
# Raw XML field order used by Transform.values / render_raw_reanim.
NUMERIC_FIELDS = ("x", "y", "kx", "ky", "sx", "sy", "f", "a")
# ReanimReader.ReadReanimTransform reads the eight floats in this order:
# mAlpha, mFrame, mScaleX, mScaleY, mSkewX, mSkewY, mTransX, mTransY.
XNB_NUMERIC_FIELDS = ("a", "f", "sx", "sy", "kx", "ky", "x", "y")
MISSING = -99999.0  # ReanimatorXnaHelpers.DEFAULT_FIELD_PLACEHOLDER
NEW, COPY_PREVIOUS, PLACEHOLDER = 0, 1, 2
MAX_TRACKS = 4096
MAX_TRANSFORMS = 32767
MAX_STRING_CHARS = 1 << 20


class ConversionError(ValueError):
    """Raised when the input is not a supported PvZ1 reanimation XNB."""


class Reader:
    def __init__(self, data: bytes, pos: int = 0, label: str = "XNB") -> None:
        self.data = data
        self.pos = pos
        self.label = label

    def remaining(self) -> int:
        return len(self.data) - self.pos

    def need(self, count: int, what: str) -> None:
        if count < 0 or count > self.remaining():
            raise ConversionError(
                "%s: truncated %s at byte %d (need %d, have %d)"
                % (self.label, what, self.pos, count, self.remaining())
            )

    def u8(self, what: str) -> int:
        self.need(1, what)
        value = self.data[self.pos]
        self.pos += 1
        return value

    def unpack(self, fmt: str, size: int, what: str):
        self.need(size, what)
        value = struct.unpack_from("<" + fmt, self.data, self.pos)[0]
        self.pos += size
        return value

    def i32(self, what: str) -> int:
        return self.unpack("i", 4, what)

    def f32(self, what: str) -> float:
        return self.unpack("f", 4, what)

    def u32(self, what: str) -> int:
        return self.unpack("I", 4, what)

    def u7(self, what: str) -> int:
        value = 0
        shift = 0
        for _ in range(5):
            byte = self.u8(what)
            value |= (byte & 0x7F) << shift
            if not (byte & 0x80):
                return value
            shift += 7
        raise ConversionError("%s: invalid 7-bit encoded integer in %s" % (self.label, what))

    def xnb_string(self, what: str) -> str:
        """XNA BinaryReader.ReadString: 7-bit UTF-8 byte count + UTF-8 bytes."""
        count = self.u7(what + " length")
        self.need(count, what)
        raw = self.data[self.pos : self.pos + count]
        self.pos += count
        try:
            return raw.decode("utf-8")
        except UnicodeDecodeError as exc:
            raise ConversionError("%s: invalid UTF-8 in %s: %s" % (self.label, what, exc))

    def payload_string(self, what: str) -> str:
        """CustomContentReader.ReadString: int32 UTF-16 code-unit count + UTF-16LE."""
        count = self.i32(what + " char count")
        if count < 0 or count > MAX_STRING_CHARS:
            raise ConversionError(
                "%s: invalid string length %d for %s at byte %d"
                % (self.label, count, what, self.pos - 4)
            )
        self.need(count * 2, what)
        raw = self.data[self.pos : self.pos + count * 2]
        self.pos += count * 2
        try:
            return raw.decode("utf-16-le")
        except UnicodeDecodeError as exc:
            raise ConversionError("%s: invalid UTF-16LE in %s: %s" % (self.label, what, exc))


@dataclass
class Transform:
    """One resolved raw XML transform.

    Numeric values are kept in the XNB/raw input coordinate system. Placeholder
    and CopyPrevious have already been resolved so every value can be written
    explicitly; this avoids depending on raw XML omission rules.
    """

    values: Tuple[float, ...]
    image: str
    font: str
    text: str


@dataclass
class Track:
    name: str
    frames: List[Transform]


@dataclass
class Definition:
    do_scale: bool
    fps: float
    tracks: List[Track]


def decode_xnb_payload(data: bytes) -> Tuple[bytes, str]:
    """Validate the XNB container and return (primary payload, reader name)."""
    reader = Reader(data, 0, "XNB")
    if len(data) < 10 or data[:3] != b"XNB":
        raise ConversionError("not an XNB file (missing XNB magic)")
    platform = data[3]
    version = data[4]
    flags = data[5]
    declared_size = struct.unpack_from("<I", data, 6)[0]
    if version != 5:
        # XNA 4 / MonoGame XNB payloads used by the game are version 5.
        raise ConversionError("unsupported XNB version %d (expected 5)" % version)
    if flags & 0x80:
        raise ConversionError(
            "compressed XNB (flag 0x%02X) is not supported; use an uncompressed XNB. "
            "All 124 reanim XNB files shipped by this project are uncompressed." % flags
        )
    if flags & 0x7F:
        raise ConversionError("unsupported XNB flags 0x%02X" % flags)
    if declared_size != len(data):
        raise ConversionError(
            "XNB header declares %d bytes but file has %d bytes" % (declared_size, len(data))
        )
    reader.pos = 10
    reader.label = "XNB (platform=%s)" % chr(platform)
    reader_count = reader.u7("type reader count")
    if reader_count < 1 or reader_count > 4096:
        raise ConversionError("XNB: invalid type reader count %d" % reader_count)
    readers = []
    for i in range(reader_count):
        name = reader.xnb_string("type reader %d name" % i)
        ver = reader.i32("type reader %d version" % i)
        readers.append((name, ver))
    shared_count = reader.u7("shared resource count")
    if shared_count != 0:
        raise ConversionError("XNB with shared resources is not supported")
    type_id = reader.u7("primary object type id")
    if type_id < 1 or type_id > len(readers):
        raise ConversionError("XNB: invalid primary object type id %d" % type_id)
    type_name, type_version = readers[type_id - 1]
    if "Sexy.TodLib.ReanimReader" not in type_name:
        raise ConversionError(
            "XNB is not a PvZ1 reanimation (type reader is %r)" % type_name
        )
    if type_version != 0:
        raise ConversionError("unsupported ReanimReader version %d" % type_version)
    return data[reader.pos :], type_name


def parse_reanim_payload(payload: bytes) -> Definition:
    """Mirror ReanimReader.Read + ReanimatorXnaHelpers.ReanimationLoadDefinition."""
    r = Reader(payload, 0, "ReanimReader payload")
    # The engine stores doScale only while reading. We write it into the raw XML
    # header while keeping numeric x/y in their original raw input units.
    do_scale = r.u8("doScale boolean") != 0
    fps = r.f32("fps")
    if not math.isfinite(fps) or fps <= 0 or fps > 240:
        raise ConversionError("invalid fps %r" % fps)
    track_count = r.i32("track count")
    if track_count < 1 or track_count > MAX_TRACKS:
        raise ConversionError("invalid track count %d" % track_count)
    tracks: List[Track] = []
    # ReanimReader.previous is static: CopyPrevious reuses the most recent
    # stored transform, even across track boundaries.
    previous_stored: Optional[Tuple[List[float], str, str, str]] = None
    for ti in range(track_count):
        where = "track %d" % ti
        name = r.payload_string(where + " name")
        if not name.strip():
            raise ConversionError("%s has an empty name" % where)
        frame_count = r.i32(where + " transform count")
        if frame_count < 0 or frame_count > MAX_TRANSFORMS:
            raise ConversionError("%s (%s) has invalid frame count %d" % (where, name, frame_count))
        # These are the per-track defaults used by ReanimationLoadDefinition.
        prev_values = list(DEFAULT_NUMERIC)
        prev_image = ""
        prev_font = ""
        prev_text = ""
        frames: List[Transform] = []
        for fi in range(frame_count):
            fwhere = "%s (%s) frame %d" % (where, name, fi)
            opt = r.u8(fwhere + " optimisation type")
            if opt not in (NEW, COPY_PREVIOUS, PLACEHOLDER):
                raise ConversionError("%s has unknown optimisation type %d" % (fwhere, opt))
            if opt == PLACEHOLDER:
                # ReanimReader.GetDefault(): every field is the missing
                # placeholder, which the fill-in pass resolves to the previous
                # effective frame of this track.
                stored_values = [MISSING] * len(NUMERIC_FIELDS)
                stored_image = ""
                stored_font = ""
                stored_text = ""
            elif opt == COPY_PREVIOUS:
                if previous_stored is None:
                    raise ConversionError("%s uses CopyPrevious without a previous transform" % fwhere)
                stored_values = list(previous_stored[0])
                stored_image, stored_font, stored_text = previous_stored[1], previous_stored[2], previous_stored[3]
            else:
                # ReanimReader order is mFontName, mImageName, mText.
                stored_font = r.payload_string(fwhere + " font name")
                stored_image = r.payload_string(fwhere + " image name")
                stored_text = r.payload_string(fwhere + " text")
                stored_by_field: dict = {}
                for field in XNB_NUMERIC_FIELDS:
                    value = r.f32(fwhere + " " + field)
                    if not math.isfinite(value):
                        raise ConversionError("%s has non-finite %s" % (fwhere, field))
                    stored_by_field[field] = value
                # Reorder from the XNB wire order into raw XML field order.
                stored_values = [stored_by_field[field] for field in NUMERIC_FIELDS]
            previous_stored = (list(stored_values), stored_image, stored_font, stored_text)

            # ReanimationFillInMissingData fills the -99999 placeholder from
            # the previous effective frame. Since coordinate scaling is linear
            # with zero fixed point, carrying the previous raw numeric input
            # gives the exact same result when raw XML is re-imported.
            values = []
            for stored, previous in zip(stored_values, prev_values):
                values.append(previous if stored == MISSING else stored)
            # XNB image/font/text use null/empty to mean inheritance too.
            image = stored_image if stored_image != "" else prev_image
            font = stored_font if stored_font != "" else prev_font
            text = stored_text if stored_text != "" else prev_text
            prev_values = values
            prev_image, prev_font, prev_text = image, font, text
            frames.append(Transform(tuple(values), image, font, text))
        if frame_count == 0:
            # raw XML importer requires at least one frame per track.
            raise ConversionError("%s (%s) has zero frames; raw .reanim cannot represent it" % (where, name))
        tracks.append(Track(name, frames))
    if r.remaining() != 0:
        raise ConversionError(
            "ReanimReader payload has %d unexpected trailing bytes" % r.remaining()
        )
    return Definition(do_scale, fps, tracks)


def parse_xnb(data: bytes) -> Definition:
    payload, _ = decode_xnb_payload(data)
    return parse_reanim_payload(payload)


def fmt(value: float) -> str:
    """Shortest fixed-precision decimal that round-trips a binary32 value."""
    if not math.isfinite(value):
        raise ConversionError("non-finite value cannot be written to raw XML")
    # Nine significant digits are enough for every IEEE-754 float32.
    return format(value, ".9g")


def escape_text(text: str) -> str:
    # Escape CR so XML newline normalization cannot alter authored text.
    return (
        text.replace("&", "&amp;")
        .replace("<", "&lt;")
        .replace(">", "&gt;")
        .replace("\r", "&#13;")
    )


def render_raw_reanim(defn: Definition) -> str:
    lines: List[str] = []
    lines.append("<doScale>%d</doScale>" % (1 if defn.do_scale else 0))
    lines.append("<fps>%s</fps>" % fmt(defn.fps))
    for track in defn.tracks:
        lines.append("<track>")
        lines.append("<name>%s</name>" % escape_text(track.name))
        for frame in track.frames:
            parts = ["<t>"]
            for field, value in zip(NUMERIC_FIELDS, frame.values):
                parts.append("<%s>%s</%s>" % (field, fmt(value), field))
            parts.append("<i>%s</i>" % escape_text(frame.image))
            parts.append("<font>%s</font>" % escape_text(frame.font))
            parts.append("<text>%s</text>" % escape_text(frame.text))
            parts.append("</t>")
            lines.append("".join(parts))
        lines.append("</track>")
    return "\n".join(lines) + "\n"


def convert_bytes(data: bytes) -> Tuple[str, Definition]:
    definition = parse_xnb(data)
    return render_raw_reanim(definition), definition


def convert_file(src: Path, dst: Path, force: bool) -> Definition:
    if dst.exists() and not force:
        raise ConversionError("output exists: %s (use --force to overwrite)" % dst)
    data = src.read_bytes()
    xml, definition = convert_bytes(data)
    dst.parent.mkdir(parents=True, exist_ok=True)
    # write_bytes avoids Windows text-mode CRLF translation in XML content.
    dst.write_bytes(xml.encode("utf-8"))
    return definition


def iter_inputs(path: Path) -> Tuple[List[Path], bool]:
    if path.is_dir():
        files = sorted((p for p in path.glob("*.xnb") if p.is_file()), key=lambda p: p.name.lower())
        if not files:
            raise ConversionError("no .xnb files found in directory: %s" % path)
        return files, True
    if not path.is_file():
        raise ConversionError("input does not exist or is not a file: %s" % path)
    return [path], False


def main(argv: Optional[Sequence[str]] = None) -> int:
    parser = argparse.ArgumentParser(
        description="Convert PvZ1 reanimation .xnb files to editable raw .reanim XML.",
        epilog="Examples:\n"
        "  convert_xnb_to_reanim.py Zombie.xnb\n"
        "  convert_xnb_to_reanim.py Zombie.xnb -o work/Zombie.reanim\n"
        "  convert_xnb_to_reanim.py Content/reanim -o work/reanim",
        formatter_class=argparse.RawDescriptionHelpFormatter,
    )
    parser.add_argument("input", type=Path, help="an .xnb file, or a directory of .xnb files (non-recursive)")
    parser.add_argument("-o", "--output", type=Path, help="output .reanim file or output directory")
    parser.add_argument("-f", "--force", action="store_true", help="overwrite existing output files")
    parser.add_argument("-q", "--quiet", action="store_true", help="only print errors")
    args = parser.parse_args(argv)
    total_tracks = total_frames = 0
    try:
        inputs, is_dir = iter_inputs(args.input)
        if args.output is None:
            out_dir: Optional[Path] = None if is_dir else args.input.parent
            out_file: Optional[Path] = None
        elif args.output.suffix.lower() == ".reanim" and not args.output.is_dir() and len(inputs) == 1:
            out_file, out_dir = args.output, None
        else:
            out_file, out_dir = None, args.output
        for src in inputs:
            dst = out_file if out_file is not None else (
                (out_dir if out_dir is not None else src.parent) / (src.stem + ".reanim")
            )
            definition = convert_file(src, dst, args.force)
            frames = sum(len(t.frames) for t in definition.tracks)
            total_tracks += len(definition.tracks)
            total_frames += frames
            if not args.quiet:
                print(
                    "%s -> %s  [%d tracks, %d frames, fps %s, doScale %d]"
                    % (src, dst, len(definition.tracks), frames, fmt(definition.fps), 1 if definition.do_scale else 0)
                )
        if not args.quiet and len(inputs) > 1:
            print("Converted %d files, %d tracks, %d frames." % (len(inputs), total_tracks, total_frames))
        return 0
    except (ConversionError, OSError) as exc:
        print("error: %s" % exc, file=sys.stderr)
        return 1


if __name__ == "__main__":
    sys.exit(main())
