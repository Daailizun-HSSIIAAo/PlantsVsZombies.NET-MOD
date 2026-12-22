#!/usr/bin/env python3
"""PvZ1 Reanim 本地实时查看器（Python 标准库 HTTP 服务 + 浏览器前端）。

支持直接查看：
  - 原版 Content/reanim/*.xnb（ReanimReader 负载，无需转换）
  - raw .reanim XML（PopStudio 风格，无根节点也可）
  - PC .reanim.compiled（0xDEADFED4 + zlib 或裸 0xB393B4C0 负载）

图集从 AtlasResources_480x800.cs 解析，页面图片来自
Content/images/480x800，所有坐标按游戏 480x800 (S=0.8, doScale→×1.5)
的绘制语义换算为引擎坐标。

用法:
    python tools/reanim_viewer.py
    python tools/reanim_viewer.py --port 8765 --open
    python tools/reanim_viewer.py --content path/to/Content --library-dir extra/dir

仅依赖 Python 3 标准库。
"""

from __future__ import annotations

import argparse
import json
import math
import os
import re
import struct
import sys
import threading
import time
import urllib.parse
import webbrowser
import zlib
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from typing import Any, Dict, List, Optional, Sequence, Tuple


SCRIPT_DIR = Path(__file__).resolve().parent
REPO_ROOT = SCRIPT_DIR.parent
WEB_DIR = SCRIPT_DIR / "reanim_viewer_web"

DEFAULT_CONTENT_CANDIDATES = (
    REPO_ROOT / "DotNETPvZ_DX_PC" / "bin" / "Release" / "netcoreapp3.1" / "Content",
    REPO_ROOT / "DotNETPvZ_GL_PC" / "bin" / "Release" / "netcoreapp3.1" / "Content",
    REPO_ROOT / "DotNETPvZ_Android" / "Assets" / "Content",
)
DEFAULT_ATLAS_CS = REPO_ROOT / "DotNETPvZ_Shared" / "AtlasResources_480x800.cs"
DEFAULT_ARTIFACT_REANIM_DIR = REPO_ROOT / "artifacts" / "xnb_to_reanim" / "all"

# ReanimReader XNB 使用 -99999 作为“缺失字段”占位；raw/compiled 使用 -10000。
XNB_MISSING = -99999.0
LEGACY_MISSING = -10000.0
COMPILED_COOKIE = 0xDEADFED4
COMPILED_SCHEMA = 0xB393B4C0
# Constants.InvertAndScale 在 480x800 下的系数: 1.875 * S(0.8) = 1.5
XNB_480X800_SCALE = 1.875 * 0.8

FIELD_NAMES = ("x", "y", "kx", "ky", "sx", "sy", "f", "a")
DEFAULT_FIELDS = {"x": 0.0, "y": 0.0, "kx": 0.0, "ky": 0.0, "sx": 1.0, "sy": 1.0, "f": 0.0, "a": 1.0}

MAX_TRACKS_RAW = 256
MAX_TRACKS_XNB = 4096
MAX_FRAMES = 32767
MAX_STRING_BYTES = 1024 * 1024
MAX_PAYLOAD_BYTES = 64 * 1024 * 1024
MAX_UPLOAD_BYTES = 128 * 1024 * 1024


class ParseError(ValueError):
    """输入不是可解析的 reanim，或格式校验失败。"""


# ---------------------------------------------------------------------------
# 二进制读取辅助
# ---------------------------------------------------------------------------


class Reader:
    def __init__(self, data: bytes, pos: int = 0, label: str = "数据") -> None:
        self.data = data
        self.pos = pos
        self.label = label

    def remaining(self) -> int:
        return len(self.data) - self.pos

    def need(self, count: int, what: str) -> None:
        if count < 0 or count > self.remaining():
            raise ParseError(
                "%s: %s 数据不足（偏移 %d，需要 %d 字节，剩余 %d 字节）"
                % (self.label, what, self.pos, count, self.remaining())
            )

    def take(self, count: int, what: str) -> bytes:
        self.need(count, what)
        out = self.data[self.pos : self.pos + count]
        self.pos += count
        return out

    def skip(self, count: int, what: str) -> None:
        self.need(count, what)
        self.pos += count

    def u8(self, what: str) -> int:
        self.need(1, what)
        value = self.data[self.pos]
        self.pos += 1
        return value

    def unpack(self, fmt: str, size: int, what: str) -> Any:
        self.need(size, what)
        value = struct.unpack_from("<" + fmt, self.data, self.pos)[0]
        self.pos += size
        return value

    def i32(self, what: str) -> int:
        return self.unpack("i", 4, what)

    def u32(self, what: str) -> int:
        return self.unpack("I", 4, what)

    def f32(self, what: str) -> float:
        value = self.unpack("f", 4, what)
        if not math.isfinite(value):
            raise ParseError("%s: %s 不是有限浮点数" % (self.label, what))
        return value

    def u7(self, what: str) -> int:
        value = 0
        shift = 0
        for _ in range(5):
            byte = self.u8(what)
            value |= (byte & 0x7F) << shift
            if not (byte & 0x80):
                return value
            shift += 7
        raise ParseError("%s: %s 的 7-bit 整数过长" % (self.label, what))

    def xnb_string(self, what: str) -> str:
        """XNA BinaryReader.ReadString: u7 字节数 + UTF-8。"""
        count = self.u7(what + " 长度")
        if count > MAX_STRING_BYTES:
            raise ParseError("%s: %s 字符串过长 (%d)" % (self.label, what, count))
        raw = self.take(count, what)
        try:
            return raw.decode("utf-8")
        except UnicodeDecodeError as exc:
            raise ParseError("%s: %s 不是合法 UTF-8: %s" % (self.label, what, exc))

    def counted_utf16(self, what: str) -> str:
        """CustomContentReader.ReadString: int32 字符数 + UTF-16LE。"""
        count = self.i32(what + " 字符数")
        if count < 0 or count > MAX_STRING_BYTES:
            raise ParseError("%s: %s 长度非法 (%d)" % (self.label, what, count))
        raw = self.take(count * 2, what)
        try:
            return raw.decode("utf-16-le")
        except UnicodeDecodeError as exc:
            raise ParseError("%s: %s 不是合法 UTF-16LE: %s" % (self.label, what, exc))

    def net_string(self, what: str) -> str:
        """compiled 字符串: 小端 u32 字节数 + UTF-8。"""
        count = self.u32(what + " 长度")
        if count > MAX_STRING_BYTES:
            raise ParseError("%s: %s 字符串过长 (%d 字节)" % (self.label, what, count))
        raw = self.take(count, what)
        try:
            return raw.decode("utf-8")
        except UnicodeDecodeError as exc:
            raise ParseError("%s: %s 不是合法 UTF-8: %s" % (self.label, what, exc))


def _f(v: float) -> float:
    """把 float32 结果收成 9 位有效数字的十进制，减小 JSON 体积并完整回读 float32。"""
    if not math.isfinite(v):
        return v
    return float(format(v, ".9g"))


def _make_frame(
    x: float,
    y: float,
    kx: float,
    ky: float,
    sx: float,
    sy: float,
    f: float,
    a: float,
    image: str = "",
    font: str = "",
    text: str = "",
    compact: bool = False,
) -> Dict[str, Any]:
    conv = _f if compact else (lambda value: value)
    frame: Dict[str, Any] = {
        "x": conv(x),
        "y": conv(y),
        "kx": conv(kx),
        "ky": conv(ky),
        "sx": conv(sx),
        "sy": conv(sy),
        "f": conv(f),
        "a": conv(a),
    }
    if image:
        frame["i"] = image
    if font:
        frame["font"] = font
    if text:
        frame["text"] = text
    return frame


def _validate_header(fps: float, track_count: int, max_tracks: int, label: str) -> None:
    if not (math.isfinite(fps) and 0.0 < fps <= 240.0):
        raise ParseError("%s: fps 非法 (%r)，应在 (0, 240]" % (label, fps))
    if track_count < 1 or track_count > max_tracks:
        raise ParseError("%s: 轨道数 %d 超出范围 1..%d" % (label, track_count, max_tracks))


def _validate_tracks(tracks: List[Dict[str, Any]], label: str) -> None:
    for index, track in enumerate(tracks):
        name = track.get("name", "")
        if not isinstance(name, str) or not name.strip():
            raise ParseError("%s: 第 %d 条轨道名称为空" % (label, index))
        frames = track.get("frames", [])
        if len(frames) < 1 or len(frames) > MAX_FRAMES:
            raise ParseError(
                "%s: 轨道 '%s' 帧数 %d 超出范围 1..%d" % (label, name, len(frames), MAX_FRAMES)
            )


def build_definition(
    fmt: str,
    fps: float,
    do_scale: bool,
    coord_scale: float,
    tracks: List[Dict[str, Any]],
    warnings: Optional[List[str]] = None,
) -> Dict[str, Any]:
    warn = list(warnings or [])
    frame_counts = [len(t["frames"]) for t in tracks]
    # 引擎按 track 0 的帧数作为时间轴长度；其余轨道若较短，前端会 clamp 到末帧。
    if len(set(frame_counts)) > 1:
        warn.append(
            "各轨道帧数不一致（%d..%d），时间轴采用第 0 条轨道的 %d 帧"
            % (min(frame_counts), max(frame_counts), frame_counts[0])
        )
    images = sorted(
        {
            frame["i"]
            for track in tracks
            for frame in track["frames"]
            if frame.get("i")
        }
    )
    fonts = sorted(
        {
            frame["font"]
            for track in tracks
            for frame in track["frames"]
            if frame.get("font")
        }
    )
    return {
        "format": fmt,
        "fps": _f(fps) if fmt != "raw-xml" else fps,
        "doScale": bool(do_scale),
        "coordScale": float(coord_scale),
        "frameCount": frame_counts[0],
        "trackCount": len(tracks),
        "tracks": tracks,
        "images": images,
        "fonts": fonts,
        "warnings": warn,
    }


# ---------------------------------------------------------------------------
# XNB（Sexy.TodLib.ReanimReader）
# ---------------------------------------------------------------------------


def decode_xnb_payload(data: bytes) -> bytes:
    if len(data) < 10 or data[:3] != b"XNB":
        raise ParseError("不是 XNB 文件（缺少 XNB 魔数）")
    version = data[4]
    flags = data[5]
    declared = struct.unpack_from("<I", data, 6)[0]
    if version != 5:
        raise ParseError("不支持的 XNB 版本 %d（需要 XNA 4 / 版本 5）" % version)
    if flags & 0x80:
        raise ParseError("暂不支持压缩 XNB（flags=0x%02X）；请使用未压缩的 XNB" % flags)
    if flags & 0x7F:
        raise ParseError("不支持的 XNB flags 0x%02X" % flags)
    if declared != len(data):
        raise ParseError("XNB 头部声明大小 %d 与实际大小 %d 不一致" % (declared, len(data)))

    r = Reader(data, 10, "XNB")
    reader_count = r.u7("type reader count")
    if reader_count < 1 or reader_count > 4096:
        raise ParseError("XNB: type reader 数量非法 (%d)" % reader_count)
    readers: List[Tuple[str, int]] = []
    for _ in range(reader_count):
        name = r.xnb_string("type reader name")
        version_id = r.i32("type reader version")
        readers.append((name, version_id))
    shared_count = r.u7("shared resource count")
    if shared_count != 0:
        raise ParseError("暂不支持带 shared resources 的 XNB")
    type_id = r.u7("primary object type id")
    if type_id < 1 or type_id > len(readers):
        raise ParseError("XNB: primary object type id 非法 (%d)" % type_id)
    type_name, type_version = readers[type_id - 1]
    if "Sexy.TodLib.ReanimReader" not in type_name:
        raise ParseError("XNB 不是 PvZ1 reanim（类型读取器为 %r）" % type_name)
    if type_version != 0:
        raise ParseError("不支持的 ReanimReader 版本 %d" % type_version)
    return data[r.pos :]


def parse_xnb(data: bytes) -> Dict[str, Any]:
    payload = decode_xnb_payload(data)
    r = Reader(payload, 0, "XNB ReanimReader")
    do_scale = r.u8("doScale") != 0
    fps = r.f32("fps")
    track_count = r.i32("track count")
    _validate_header(fps, track_count, MAX_TRACKS_XNB, "XNB")
    tracks: List[Dict[str, Any]] = []
    shared_prev: Optional[Tuple[Dict[str, float], str, str, str]] = None

    for ti in range(track_count):
        where = "轨道 %d" % ti
        name = r.counted_utf16(where + " 名称")
        frame_count = r.i32(where + " 帧数")
        if frame_count < 1 or frame_count > MAX_FRAMES:
            raise ParseError("XNB: %s ('%s') 帧数非法 (%d)" % (where, name, frame_count))
        raw_frames: List[Tuple[Dict[str, float], str, str, str]] = []
        for fi in range(frame_count):
            fwhere = "%s 帧 %d" % (where, fi)
            opt = r.u8(fwhere + " 优化类型")
            if opt == 0:  # New
                font = r.counted_utf16(fwhere + " font")
                image = r.counted_utf16(fwhere + " image")
                text = r.counted_utf16(fwhere + " text")
                # ReanimReader.Read 顺序: alpha, frame, scaleX, scaleY, skewX, skewY, transX, transY
                alpha = r.f32(fwhere + " alpha")
                frame_value = r.f32(fwhere + " frame")
                sx = r.f32(fwhere + " scaleX")
                sy = r.f32(fwhere + " scaleY")
                kx = r.f32(fwhere + " skewX")
                ky = r.f32(fwhere + " skewY")
                tx = r.f32(fwhere + " transX")
                ty = r.f32(fwhere + " transY")
                values = {
                    "x": tx,
                    "y": ty,
                    "kx": kx,
                    "ky": ky,
                    "sx": sx,
                    "sy": sy,
                    "f": frame_value,
                    "a": alpha,
                }
                stored = (values, image, font, text)
                shared_prev = (dict(values), image, font, text)
            elif opt == 1:  # CopyPrevious
                if shared_prev is None:
                    raise ParseError("XNB: %s 使用了 CopyPrevious 但之前没有变换" % fwhere)
                stored = (
                    dict(shared_prev[0]),
                    shared_prev[1],
                    shared_prev[2],
                    shared_prev[3],
                )
            elif opt == 2:  # Placeholder
                stored = (
                    {key: XNB_MISSING for key in FIELD_NAMES},
                    "",
                    "",
                    "",
                )
                shared_prev = stored
            else:
                raise ParseError("XNB: %s 未知优化类型 %d" % (fwhere, opt))
            raw_frames.append(stored)

        # 逐帧按 ReanimationLoadDefinition 规则继承缺失字段与空字符串。
        prev = dict(DEFAULT_FIELDS)
        prev_image = ""
        prev_font = ""
        prev_text = ""
        frames: List[Dict[str, Any]] = []
        for values, image, font, text in raw_frames:
            effective: Dict[str, float] = {}
            for key in FIELD_NAMES:
                value = values[key]
                if value == XNB_MISSING:
                    value = prev[key]
                else:
                    prev[key] = value
                effective[key] = value
            image_name = image if image != "" else prev_image
            prev_image = image_name
            font_name = font if font != "" else prev_font
            prev_font = font_name
            text_value = text if text != "" else prev_text
            prev_text = text_value

            x = effective["x"]
            y = effective["y"]
            if do_scale:
                # ReanimReader 读入时对非 -99999 的 x/y 应用 InvertAndScale；
                # 线性缩放与继承顺序可交换，因此对已解析的有效值统一乘 1.5。
                x *= XNB_480X800_SCALE
                y *= XNB_480X800_SCALE
            frames.append(
                _make_frame(
                    x,
                    y,
                    effective["kx"],
                    effective["ky"],
                    effective["sx"],
                    effective["sy"],
                    effective["f"],
                    effective["a"],
                    image_name,
                    font_name,
                    text_value,
                    compact=True,
                )
            )
        tracks.append({"name": name, "frames": frames})

    if r.remaining() != 0:
        raise ParseError("XNB ReanimReader 负载末尾有 %d 字节未消费" % r.remaining())

    warnings: List[str] = []
    return build_definition(
        "xnb",
        fps,
        do_scale,
        XNB_480X800_SCALE if do_scale else 1.0,
        tracks,
        warnings,
    )


# ---------------------------------------------------------------------------
# 原始 .reanim XML
# ---------------------------------------------------------------------------


def _decode_text(data: bytes) -> str:
    if data[:2] in (b"\xff\xfe", b"\xfe\xff"):
        try:
            return data.decode("utf-16")
        except UnicodeDecodeError as exc:
            raise ParseError("文本不是合法 UTF-16: %s" % exc)
    try:
        return data.decode("utf-8-sig")
    except UnicodeDecodeError as exc:
        raise ParseError("文本不是合法 UTF-8/UTF-16: %s" % exc)


_FLOAT_RE = re.compile(r"^[+-]?(?:\d+(?:\.\d*)?|\.\d+)(?:[eE][+-]?\d+)?$")


def _parse_float(text: Optional[str], field: str, where: str) -> float:
    raw = (text or "").strip()
    if not raw:
        raise ParseError("raw .reanim %s: <%s> 为空" % (where, field))
    # C# float.TryParse(NumberStyles.Float) 不接受 Python 的 nan/inf/下划线等写法。
    if not _FLOAT_RE.match(raw):
        raise ParseError("raw .reanim %s: <%s> 数值非法: %r" % (where, field, text))
    value = float(raw)
    if not math.isfinite(value):
        raise ParseError("raw .reanim %s: <%s> 不是有限数" % (where, field))
    return value


def _local_name(tag: Any) -> str:
    if not isinstance(tag, str):
        return ""
    return tag.rsplit("}", 1)[-1].lower()


def parse_raw_xml(data: bytes) -> Dict[str, Any]:
    import xml.etree.ElementTree as ET

    text = _decode_text(data)
    body = text.lstrip("\ufeff \t\r\n")
    if not body.startswith("<"):
        raise ParseError("不是 raw .reanim XML 文本")
    if body[:5].lower() == "<?xml":
        end = body.find("?>")
        if end < 0:
            raise ParseError("raw .reanim: XML 声明未闭合")
        body = body[end + 2 :].lstrip()
    if not (body[:5].lower().startswith("<root") or body[:7].lower().startswith("<reanim")):
        # 模拟引擎：包裹虚拟根并修补未转义的 & 字符。
        body = re.sub(r"&(?!(?:amp|lt|gt|quot|apos|#\d+|#x[0-9a-fA-F]+);)", "&amp;", body)
        body = "<root>" + body + "</root>"
    try:
        root = ET.fromstring(body)
    except ET.ParseError as exc:
        raise ParseError("raw .reanim: XML 语法错误: %s" % exc)

    fps: Optional[float] = None
    do_scale_value = 0.0
    raw_tracks: List[Dict[str, Any]] = []

    for top in root:
        name = _local_name(top.tag)
        if not name:
            continue
        if name == "doscale":
            do_scale_value = _parse_float(top.text, "doScale", "根节点")
        elif name == "fps":
            fps = _parse_float(top.text, "fps", "根节点")
        elif name == "track":
            track_name: Optional[str] = None
            raw_frames: List[Dict[str, Any]] = []
            for child in top:
                cname = _local_name(child.tag)
                if not cname:
                    continue
                if cname == "name":
                    if track_name is not None:
                        raise ParseError("raw .reanim: 轨道 %d 出现重复的 <name>" % len(raw_tracks))
                    track_name = (child.text or "").strip()
                elif cname == "t":
                    where = "轨道 %d 帧 %d" % (len(raw_tracks), len(raw_frames))
                    values = dict(DEFAULT_FIELDS)
                    has = {key: False for key in FIELD_NAMES}
                    image = ""
                    font = ""
                    text_value = ""
                    has_image = has_font = has_text = False
                    for field_node in child:
                        field = _local_name(field_node.tag)
                        if not field:
                            continue
                        if field in FIELD_NAMES:
                            values[field] = _parse_float(field_node.text, field, where)
                            has[field] = True
                        elif field in ("i", "image"):
                            image = field_node.text or ""
                            has_image = True
                        elif field == "font":
                            font = field_node.text or ""
                            has_font = True
                        elif field == "text":
                            text_value = field_node.text or ""
                            has_text = True
                        elif field in ("resource", "resource2", "i2", "ipath", "i2path"):
                            if field_node.text:
                                raise ParseError(
                                    "raw .reanim %s: 不支持 TV 专用资源路径 <%s>" % (where, field)
                                )
                        else:
                            raise ParseError(
                                "raw .reanim %s: 未知变换字段 <%s>" % (where, field_node.tag)
                            )
                    raw_frames.append(
                        {
                            "values": values,
                            "has": has,
                            "image": image,
                            "font": font,
                            "text": text_value,
                            "has_image": has_image,
                            "has_font": has_font,
                            "has_text": has_text,
                        }
                    )
                else:
                    raise ParseError("raw .reanim: 未知轨道元素 <%s>" % child.tag)
            if not track_name:
                raise ParseError("raw .reanim: 第 %d 条轨道缺少 <name>" % len(raw_tracks))
            raw_tracks.append({"name": track_name, "raw_frames": raw_frames})
        elif name in ("meta", "metadata"):
            continue
        else:
            raise ParseError("raw .reanim: 未知顶层元素 <%s>" % top.tag)

    if fps is None:
        raise ParseError("raw .reanim: 缺少 <fps>")
    _validate_header(fps, len(raw_tracks), MAX_TRACKS_RAW, "raw .reanim")
    do_scale = do_scale_value != 0.0

    tracks: List[Dict[str, Any]] = []
    for track_info in raw_tracks:
        prev = dict(DEFAULT_FIELDS)
        prev_image = ""
        prev_font = ""
        prev_text = ""
        frames: List[Dict[str, Any]] = []
        for raw_frame in track_info["raw_frames"]:
            effective: Dict[str, float] = {}
            for key in FIELD_NAMES:
                if raw_frame["has"][key]:
                    value = raw_frame["values"][key]
                else:
                    value = prev[key]
                prev[key] = value
                effective[key] = value
            if raw_frame["has_image"]:
                image_name = raw_frame["image"]
            else:
                image_name = prev_image
            prev_image = image_name
            if raw_frame["has_font"]:
                font_name = raw_frame["font"]
            else:
                font_name = prev_font
            prev_font = font_name
            if raw_frame["has_text"]:
                text_value = raw_frame["text"]
            else:
                text_value = prev_text
            prev_text = text_value

            x = effective["x"]
            y = effective["y"]
            if do_scale:
                # ModLegacyReanim.BuildRawEngine 只跳过 -10000 占位。
                if x != LEGACY_MISSING:
                    x *= XNB_480X800_SCALE
                if y != LEGACY_MISSING:
                    y *= XNB_480X800_SCALE
            frames.append(
                _make_frame(
                    x,
                    y,
                    effective["kx"],
                    effective["ky"],
                    effective["sx"],
                    effective["sy"],
                    effective["f"],
                    effective["a"],
                    image_name,
                    font_name,
                    text_value,
                    compact=False,
                )
            )
        tracks.append({"name": track_info["name"], "frames": frames})

    _validate_tracks(tracks, "raw .reanim")
    warnings: List[str] = []
    if do_scale_value not in (0.0, 1.0):
        warnings.append("raw .reanim 的 <doScale> 值为 %s，按非零处理" % format(do_scale_value, ".9g"))
    return build_definition(
        "raw-xml",
        fps,
        do_scale,
        XNB_480X800_SCALE if do_scale else 1.0,
        tracks,
        warnings,
    )


# ---------------------------------------------------------------------------
# PC .reanim.compiled（0xDEADFED4 + zlib / 裸 0xB393B4C0）
# ---------------------------------------------------------------------------


def _inflate_compiled(blob: bytes, declared: int) -> bytes:
    if declared == 0 or declared > MAX_PAYLOAD_BYTES:
        raise ParseError("compiled: 声明的解压大小非法 (%d)" % declared)
    if len(blob) < 6:
        raise ParseError("compiled: zlib 流被截断")
    if (blob[0] & 0x0F) != 8 or ((blob[0] << 8) + blob[1]) % 31 != 0:
        raise ParseError("compiled: zlib 头非法")
    obj = zlib.decompressobj()
    try:
        out = obj.decompress(blob, declared + 1)
        out += obj.flush()
    except zlib.error as exc:
        raise ParseError("compiled: zlib 解压失败: %s" % exc)
    if not obj.eof:
        raise ParseError("compiled: zlib 流不完整")
    if obj.unused_data:
        raise ParseError("compiled: zlib 流后有多余 %d 字节" % len(obj.unused_data))
    if len(out) != declared:
        raise ParseError("compiled: 解压得到 %d 字节，但头部声明 %d 字节" % (len(out), declared))
    return out


def parse_compiled(data: bytes) -> Dict[str, Any]:
    if len(data) < 4:
        raise ParseError("compiled: 文件过短")
    magic = struct.unpack_from("<I", data, 0)[0]
    if magic == COMPILED_COOKIE:
        if len(data) < 8:
            raise ParseError("compiled: 头部被截断")
        declared = struct.unpack_from("<I", data, 4)[0]
        payload = _inflate_compiled(data[8:], declared)
    elif magic == COMPILED_SCHEMA:
        payload = data
    else:
        raise ParseError(
            "compiled: 不是 0xDEADFED4 zlib 容器或 0xB393B4C0 裸负载（魔数 0x%08X）" % magic
        )
    if len(payload) > MAX_PAYLOAD_BYTES:
        raise ParseError("compiled: 负载超过 %d 字节" % MAX_PAYLOAD_BYTES)

    r = Reader(payload, 0, "compiled")
    schema = r.u32("schema")
    if schema != COMPILED_SCHEMA:
        raise ParseError("compiled: schema 0x%08X 不受支持" % schema)
    r.skip(4, "reserved 0")
    track_count = r.u32("track count")
    fps = r.f32("fps")
    _validate_header(fps, track_count, MAX_TRACKS_RAW, "compiled")
    r.skip(4, "reserved 1")
    header_size = r.u32("track header size")
    if header_size != 12:
        raise ParseError("compiled: 轨道头大小应为 12，实际 %d" % header_size)
    counts: List[int] = []
    for ti in range(track_count):
        r.skip(8, "轨道 %d 头部前缀" % ti)
        frame_count = r.u32("轨道 %d 帧数" % ti)
        if frame_count < 1 or frame_count > MAX_FRAMES:
            raise ParseError("compiled: 轨道 %d 帧数 %d 超出范围 1..%d" % (ti, frame_count, MAX_FRAMES))
        counts.append(frame_count)

    tracks: List[Dict[str, Any]] = []
    # compiled 的 x/y 已经在引擎坐标空间，ModLegacyReanim 不再应用 InvertAndScale。
    for ti, frame_count in enumerate(counts):
        name = r.net_string("轨道 %d 名称" % ti).strip()
        where = "compiled 轨道 %d ('%s')" % (ti, name)
        transform_size = r.u32(where + " 变换大小")
        if transform_size != 44:
            raise ParseError("compiled: %s 变换大小应为 44，实际 %d" % (where, transform_size))
        r.need(frame_count * 44, where + " 变换数组")
        values_list: List[Dict[str, float]] = []
        for fi in range(frame_count):
            # compiled 字段顺序: x, y, kx, ky, sx, sy, f, a，随后 12 字节保留。
            values: Dict[str, float] = {}
            for key in FIELD_NAMES:
                values[key] = r.f32("%s 帧 %d %s" % (where, fi, key))
            r.skip(12, "%s 帧 %d 保留字段" % (where, fi))
            values_list.append(values)
        images = [r.net_string("%s 图像名 %d" % (where, i)) for i in range(frame_count)]
        fonts = [r.net_string("%s 字体名 %d" % (where, i)) for i in range(frame_count)]
        texts = [r.net_string("%s 文本 %d" % (where, i)) for i in range(frame_count)]

        prev = dict(DEFAULT_FIELDS)
        prev_image = ""
        prev_font = ""
        prev_text = ""
        frames: List[Dict[str, Any]] = []
        for fi in range(frame_count):
            values = values_list[fi]
            effective: Dict[str, float] = {}
            for key in FIELD_NAMES:
                value = values[key]
                if value == LEGACY_MISSING:
                    value = prev[key]
                else:
                    prev[key] = value
                effective[key] = value
            image_name = images[fi] if images[fi] != "" else prev_image
            prev_image = image_name
            font_name = fonts[fi] if fonts[fi] != "" else prev_font
            prev_font = font_name
            text_value = texts[fi] if texts[fi] != "" else prev_text
            prev_text = text_value
            frames.append(
                _make_frame(
                    effective["x"],
                    effective["y"],
                    effective["kx"],
                    effective["ky"],
                    effective["sx"],
                    effective["sy"],
                    effective["f"],
                    effective["a"],
                    image_name,
                    font_name,
                    text_value,
                    compact=True,
                )
            )
        tracks.append({"name": name, "frames": frames})

    if r.remaining() != 0:
        raise ParseError("compiled: 负载末尾有 %d 字节未消费" % r.remaining())
    _validate_tracks(tracks, "compiled")
    return build_definition("compiled", fps, False, 1.0, tracks, [])


# ---------------------------------------------------------------------------
# 统一入口
# ---------------------------------------------------------------------------


def parse_reanim_bytes(data: bytes, filename: str = "") -> Dict[str, Any]:
    """按内容识别并解析 .xnb / raw .reanim XML / .reanim.compiled。"""
    if not data:
        raise ParseError("文件为空")
    if data[:3] == b"XNB":
        return parse_xnb(data)
    if len(data) >= 4:
        magic = struct.unpack_from("<I", data, 0)[0]
        if magic in (COMPILED_COOKIE, COMPILED_SCHEMA):
            return parse_compiled(data)
    # 文本格式：带 BOM，或去掉空白后以 '<' 开头。
    head = data[:4]
    if (
        head.startswith(b"\xef\xbb\xbf")
        or head[:2] in (b"\xff\xfe", b"\xfe\xff")
        or head.lstrip()[:1] == b"<"
    ):
        try:
            return parse_raw_xml(data)
        except ParseError:
            # 若扩展名明确是 compiled，给出更贴切的错误；否则保留 XML 错误。
            if filename.lower().endswith(".compiled"):
                return parse_compiled(data)
            raise
    if filename.lower().endswith(".xnb"):
        raise ParseError("文件扩展名为 .xnb，但缺少 XNB 魔数")
    if filename.lower().endswith(".compiled"):
        return parse_compiled(data)
    raise ParseError("无法识别的 reanim 格式（既不是 XNB、raw XML，也不是 compiled）")


# ---------------------------------------------------------------------------
# 图集解析（AtlasResources_480x800.cs + Content/images/480x800）
# ---------------------------------------------------------------------------

_ATLAS_METHOD_RE = re.compile(r"public\s+override\s+void\s+(\w+)\s*\(\)\s*\{")
_ATLAS_PAGE_RE = re.compile(r"new\s+Image\(\s*Resources\.(IMAGE_\w+)\s*,")
_ATLAS_INFO_RE = re.compile(
    r"new\s+UNPACK_INFO\(\s*AtlasResources\.(\w+)\s*,\s*"
    r"(-?\d+)\s*,\s*(-?\d+)\s*,\s*(-?\d+)\s*,\s*(-?\d+)\s*,\s*"
    r"(-?\d+)\s*,\s*(-?\d+)\s*,\s*AnimType\.(\w+)\s*,\s*"
    r"(-?\d+)\s*,\s*(-?\d+)\s*,\s*(-?\d+)\s*\)"
)
_PAGE_FILE_OVERRIDES = {"LOC_EN": "en/loc.png"}


def _read_png_size(path: Path) -> Optional[Tuple[int, int]]:
    try:
        with open(path, "rb") as fh:
            head = fh.read(24)
    except OSError:
        return None
    if len(head) < 24 or head[:8] != b"\x89PNG\r\n\x1a\n":
        return None
    width, height = struct.unpack_from(">II", head, 16)
    return int(width), int(height)


def _resolve_page_file(core: str, images_dir: Path) -> Optional[Path]:
    override = _PAGE_FILE_OVERRIDES.get(core)
    if override:
        candidate = images_dir / override
        if candidate.is_file():
            return candidate
    try:
        entries = [p for p in images_dir.iterdir() if p.is_file()]
    except OSError:
        return None
    by_lower = {p.name.lower(): p for p in entries}
    for ext in (".png", ".jpg", ".jpeg"):
        candidate = by_lower.get((core + ext).lower())
        if candidate is not None:
            return candidate
    # 去掉下划线/大小写做宽松匹配（例如 IMAGE_PLANTSZOMBIES -> PlantsZombies.png）
    norm_core = core.replace("_", "").lower()
    for p in entries:
        if p.suffix.lower() not in (".png", ".jpg", ".jpeg"):
            continue
        if p.stem.replace("_", "").lower() == norm_core:
            return p
    return None


def load_atlas(atlas_cs: Path, images_dir: Path) -> Tuple[Dict[str, Any], Dict[str, Path]]:
    if not atlas_cs.is_file():
        raise ParseError("找不到图集源码: %s" % atlas_cs)
    if not images_dir.is_dir():
        raise ParseError("找不到图集图片目录: %s" % images_dir)
    text = atlas_cs.read_text(encoding="utf-8-sig")
    matches = list(_ATLAS_METHOD_RE.finditer(text))
    page_files: Dict[str, Optional[Path]] = {}
    images: Dict[str, Dict[str, Any]] = {}

    for index, match in enumerate(matches):
        start = match.end()
        end = matches[index + 1].start() if index + 1 < len(matches) else len(text)
        block = text[start:end]
        page_match = _ATLAS_PAGE_RE.search(block)
        if not page_match:
            continue
        page_const = page_match.group(1)
        core = page_const[6:] if page_const.startswith("IMAGE_") else page_const
        if core not in page_files:
            page_files[core] = _resolve_page_file(core, images_dir)
        page_key = core
        for info in _ATLAS_INFO_RE.findall(block):
            (
                name,
                x_s,
                y_s,
                w_s,
                h_s,
                rows_s,
                cols_s,
                anim_type,
                frame_delay_s,
                begin_delay_s,
                end_delay_s,
            ) = info
            images[name] = {
                "p": page_key,
                "x": int(x_s),
                "y": int(y_s),
                "w": int(w_s),
                "h": int(h_s),
                "rows": max(1, int(rows_s)),
                "cols": max(1, int(cols_s)),
                "at": anim_type,
                "fd": int(frame_delay_s),
                "bd": int(begin_delay_s),
                "ed": int(end_delay_s),
            }

    pages_json: Dict[str, Any] = {}
    available_pages: Dict[str, Path] = {}
    for key, file_path in sorted(page_files.items()):
        if file_path is not None and file_path.is_file():
            rel = file_path.relative_to(images_dir).as_posix()
            dims = _read_png_size(file_path)
            pages_json[key] = {
                "id": key,
                "file": rel,
                "url": "/atlas/" + urllib.parse.quote(key),
                "width": dims[0] if dims else None,
                "height": dims[1] if dims else None,
                "available": True,
            }
            available_pages[key] = file_path
        else:
            pages_json[key] = {
                "id": key,
                "file": _PAGE_FILE_OVERRIDES.get(key, key + ".png"),
                "url": None,
                "width": None,
                "height": None,
                "available": False,
            }
    atlas = {
        "images": images,
        "pages": pages_json,
        "stats": {
            "images": len(images),
            "pages": len(pages_json),
            "availablePages": len(available_pages),
            "missingPages": sorted(k for k, v in pages_json.items() if not v["available"]),
        },
    }
    return atlas, available_pages


# ---------------------------------------------------------------------------
# 服务上下文 / 资源库
# ---------------------------------------------------------------------------


class ViewerContext:
    def __init__(
        self,
        content_dir: Path,
        atlas_cs: Path,
        images_dir: Path,
        library_dirs: Sequence[Path],
    ) -> None:
        self.content_dir = content_dir
        self.atlas_cs = atlas_cs
        self.images_dir = images_dir
        self.library_dirs = [Path(p).resolve() for p in library_dirs]
        self.library_roots: List[Path] = []
        reanim_dir = content_dir / "reanim"
        if reanim_dir.is_dir():
            self.library_roots.append(reanim_dir.resolve())
        if DEFAULT_ARTIFACT_REANIM_DIR.is_dir():
            self.library_roots.append(DEFAULT_ARTIFACT_REANIM_DIR.resolve())
        for d in self.library_dirs:
            if d not in self.library_roots:
                self.library_roots.append(d)
        self.extra_library_dirs = [d for d in self.library_dirs if d.is_dir()]
        self._atlas_lock = threading.Lock()
        self._atlas_cache: Optional[Dict[str, Any]] = None
        self._atlas_pages: Dict[str, Path] = {}
        self._atlas_sig: Optional[Tuple[int, int]] = None
        # 启动时立即解析一次，以便尽早暴露路径问题并打印统计。
        self.load_atlas(force=True)

    def load_atlas(self, force: bool = False) -> Dict[str, Any]:
        try:
            st = self.atlas_cs.stat()
            sig = (st.st_mtime_ns, st.st_size)
        except OSError:
            sig = None
        with self._atlas_lock:
            if not force and self._atlas_cache is not None and sig == self._atlas_sig:
                return self._atlas_cache
            atlas, pages = load_atlas(self.atlas_cs, self.images_dir)
            self._atlas_cache = atlas
            self._atlas_pages = pages
            self._atlas_sig = sig
            return atlas

    def get_atlas_pages(self) -> Dict[str, Path]:
        self.load_atlas()
        with self._atlas_lock:
            return dict(self._atlas_pages)

    def validate_library_path(self, raw_path: str) -> Path:
        if not raw_path:
            raise ParseError("缺少 path 参数")
        try:
            path = Path(raw_path).resolve(strict=True)
        except (OSError, RuntimeError):
            raise ParseError("文件不存在: %s" % raw_path)
        if not path.is_file():
            raise ParseError("不是文件: %s" % raw_path)
        allowed = any(path == root or root in path.parents for root in self.library_roots)
        if not allowed:
            raise ParseError("路径不在资源库目录中: %s" % raw_path)
        lower = path.name.lower()
        if not lower.endswith((".xnb", ".reanim", ".compiled")):
            raise ParseError("不支持的文件扩展名: %s" % path.name)
        return path

    def library_payload(self) -> Dict[str, Any]:
        groups: List[Dict[str, Any]] = []

        def add_group(group_id: str, title: str, directory: Path, suffixes: Tuple[str, ...]) -> None:
            if not directory.is_dir():
                return
            files: List[Dict[str, Any]] = []
            for entry in sorted(directory.iterdir(), key=lambda p: p.name.lower()):
                if not entry.is_file():
                    continue
                lower = entry.name.lower()
                if not lower.endswith(suffixes):
                    continue
                fmt = "xnb" if lower.endswith(".xnb") else (
                    "compiled" if lower.endswith(".compiled") else "raw-xml"
                )
                label = entry.name
                for suffix in (".reanim.compiled", ".reanim", ".xnb"):
                    if lower.endswith(suffix):
                        label = entry.name[: -len(suffix)]
                        break
                try:
                    size = entry.stat().st_size
                except OSError:
                    size = 0
                try:
                    rel = entry.relative_to(REPO_ROOT).as_posix()
                except ValueError:
                    rel = str(entry)
                files.append(
                    {
                        "label": label,
                        "name": entry.name,
                        "path": str(entry.resolve()),
                        "relative": rel,
                        "size": size,
                        "format": fmt,
                    }
                )
            if files:
                try:
                    dir_rel = directory.resolve().relative_to(REPO_ROOT).as_posix()
                except ValueError:
                    dir_rel = str(directory)
                groups.append(
                    {
                        "id": group_id,
                        "title": title,
                        "dir": dir_rel,
                        "files": files,
                    }
                )

        add_group("xnb", "原版 XNB", self.content_dir / "reanim", (".xnb",))
        add_group("raw-artifacts", "raw .reanim · 转换产物", DEFAULT_ARTIFACT_REANIM_DIR, (".reanim",))
        for index, extra in enumerate(self.extra_library_dirs):
            add_group(
                "extra-%d" % index,
                "自定义 · %s" % extra.name,
                extra,
                (".xnb", ".reanim", ".compiled"),
            )
        return {"groups": groups}


# ---------------------------------------------------------------------------
# HTTP 服务
# ---------------------------------------------------------------------------


def _json_bytes(obj: Any) -> bytes:
    return json.dumps(obj, ensure_ascii=False, separators=(",", ":")).encode("utf-8")


class ViewerRequestHandler(BaseHTTPRequestHandler):
    server_version = "PvZReanimViewer/1.0"

    @property
    def ctx(self) -> ViewerContext:
        return self.server.ctx  # type: ignore[attr-defined]

    def log_message(self, fmt: str, *args: Any) -> None:
        # 默认静默访问日志，避免刷屏；错误仍在 stderr 打印。
        return

    def _send(
        self,
        status: int,
        body: bytes,
        content_type: str,
        cache_control: str = "no-store",
        extra_headers: Optional[Dict[str, str]] = None,
    ) -> None:
        try:
            self.send_response(status)
            self.send_header("Content-Type", content_type)
            self.send_header("Content-Length", str(len(body)))
            self.send_header("Cache-Control", cache_control)
            if extra_headers:
                for key, value in extra_headers.items():
                    self.send_header(key, value)
            self.end_headers()
            if self.command != "HEAD":
                self.wfile.write(body)
        except (BrokenPipeError, ConnectionResetError):
            pass

    def _send_json(self, status: int, obj: Any) -> None:
        self._send(status, _json_bytes(obj), "application/json; charset=utf-8")

    def _send_error_json(self, status: int, message: str) -> None:
        self._send_json(status, {"ok": False, "error": message})

    def _read_body(self) -> bytes:
        try:
            length = int(self.headers.get("Content-Length", "0"))
        except ValueError:
            raise ParseError("Content-Length 非法")
        if length <= 0:
            raise ParseError("请求体为空")
        if length > MAX_UPLOAD_BYTES:
            raise ParseError("上传文件过大（%d 字节）" % length)
        data = self.rfile.read(length)
        if len(data) != length:
            raise ParseError("请求体被截断")
        return data

    def do_HEAD(self) -> None:  # noqa: N802
        self.do_GET()

    def do_GET(self) -> None:  # noqa: N802
        parsed = urllib.parse.urlsplit(self.path)
        path = urllib.parse.unquote(parsed.path)
        query = urllib.parse.parse_qs(parsed.query)
        try:
            if path in ("/", "/index.html"):
                return self._serve_static("index.html", "text/html; charset=utf-8")
            if path == "/style.css":
                return self._serve_static("style.css", "text/css; charset=utf-8")
            if path == "/app.js":
                return self._serve_static("app.js", "application/javascript; charset=utf-8")
            if path == "/favicon.ico":
                return self._send(204, b"", "image/x-icon")
            if path == "/api/library":
                return self._send_json(200, {"ok": True, **self.ctx.library_payload()})
            if path == "/api/atlas":
                atlas = self.ctx.load_atlas()
                return self._send_json(200, {"ok": True, **atlas})
            if path == "/api/load":
                raw_path = (query.get("path") or [""])[0]
                file_path = self.ctx.validate_library_path(raw_path)
                data = file_path.read_bytes()
                definition = parse_reanim_bytes(data, file_path.name)
                st = file_path.stat()
                try:
                    rel = file_path.relative_to(REPO_ROOT).as_posix()
                except ValueError:
                    rel = str(file_path)
                source = {
                    "path": str(file_path),
                    "name": file_path.name,
                    "relative": rel,
                    "format": definition["format"],
                    "size": len(data),
                    "mtimeNs": st.st_mtime_ns,
                    "reloadable": True,
                }
                return self._send_json(200, {"ok": True, "def": definition, "source": source})
            if path == "/api/watch":
                raw_path = (query.get("path") or [""])[0]
                file_path = self.ctx.validate_library_path(raw_path)
                st = file_path.stat()
                return self._send_json(
                    200,
                    {"ok": True, "mtimeNs": st.st_mtime_ns, "size": st.st_size},
                )
            if path.startswith("/atlas/"):
                page_key = urllib.parse.unquote(path[len("/atlas/") :])
                pages = self.ctx.get_atlas_pages()
                page_path = pages.get(page_key)
                if page_path is None:
                    return self._send_error_json(404, "图集页不存在: %s" % page_key)
                try:
                    blob = page_path.read_bytes()
                except OSError as exc:
                    return self._send_error_json(404, "图集页读取失败: %s" % exc)
                suffix = page_path.suffix.lower()
                ctype = "image/png" if suffix == ".png" else (
                    "image/jpeg" if suffix in (".jpg", ".jpeg") else "application/octet-stream"
                )
                return self._send(
                    200,
                    blob,
                    ctype,
                    cache_control="public, max-age=3600",
                )
            return self._send_error_json(404, "未找到: %s" % path)
        except ParseError as exc:
            return self._send_error_json(400, str(exc))
        except OSError as exc:
            return self._send_error_json(500, "文件读取出错: %s" % exc)
        except Exception as exc:  # pragma: no cover - 面向本地调试
            import traceback

            traceback.print_exc()
            return self._send_error_json(500, "服务器内部错误: %s" % exc)

    def _serve_static(self, filename: str, content_type: str) -> None:
        file_path = WEB_DIR / filename
        if not file_path.is_file():
            return self._send_error_json(404, "前端资源缺失: %s" % filename)
        blob = file_path.read_bytes()
        self._send(
            200,
            blob,
            content_type,
            cache_control="no-cache",
        )

    def do_POST(self) -> None:  # noqa: N802
        parsed = urllib.parse.urlsplit(self.path)
        path = urllib.parse.unquote(parsed.path)
        query = urllib.parse.parse_qs(parsed.query)
        try:
            if path != "/api/parse":
                return self._send_error_json(404, "未找到: %s" % path)
            name = (query.get("name") or ["uploaded"])[0]
            name = os.path.basename(name) or "uploaded"
            data = self._read_body()
            definition = parse_reanim_bytes(data, name)
            label = name
            lower = name.lower()
            for suffix in (".reanim.compiled", ".reanim", ".xnb"):
                if lower.endswith(suffix):
                    label = name[: -len(suffix)]
                    break
            source = {
                "path": None,
                "name": name,
                "label": label,
                "relative": name,
                "format": definition["format"],
                "size": len(data),
                "mtimeNs": None,
                "reloadable": False,
            }
            return self._send_json(200, {"ok": True, "def": definition, "source": source})
        except ParseError as exc:
            return self._send_error_json(400, str(exc))
        except Exception as exc:  # pragma: no cover
            import traceback

            traceback.print_exc()
            return self._send_error_json(500, "服务器内部错误: %s" % exc)


class ViewerHTTPServer(ThreadingHTTPServer):
    daemon_threads = True
    allow_reuse_address = True

    def __init__(self, address: Tuple[str, int], ctx: ViewerContext) -> None:
        self.ctx = ctx
        super().__init__(address, ViewerRequestHandler)


# ---------------------------------------------------------------------------
# CLI
# ---------------------------------------------------------------------------


def default_content_dir() -> Path:
    for candidate in DEFAULT_CONTENT_CANDIDATES:
        if (candidate / "reanim").is_dir():
            return candidate
    return DEFAULT_CONTENT_CANDIDATES[0]


def build_context(args: argparse.Namespace) -> ViewerContext:
    content_dir = Path(args.content).resolve() if args.content else default_content_dir().resolve()
    if args.images:
        images_dir = Path(args.images).resolve()
    else:
        images_dir = content_dir / "images" / "480x800"
    atlas_cs = Path(args.atlas_cs).resolve() if args.atlas_cs else DEFAULT_ATLAS_CS.resolve()
    library_dirs = [Path(p).resolve() for p in (args.library_dir or [])]
    if args.content and (content_dir / "reanim").is_dir():
        # content 已通过 self.content_dir/reanim 自动加入；仍可额外加 library-dir。
        pass
    return ViewerContext(content_dir, atlas_cs, images_dir, library_dirs)


def parse_args(argv: Optional[Sequence[str]] = None) -> argparse.Namespace:
    parser = argparse.ArgumentParser(
        description="PvZ1 Reanim 本地实时查看器（XNB / raw .reanim / .reanim.compiled）",
        formatter_class=argparse.RawDescriptionHelpFormatter,
        epilog=(
            "示例:\n"
            "  python tools/reanim_viewer.py\n"
            "  python tools/reanim_viewer.py --port 8777 --open\n"
            "  python tools/reanim_viewer.py --content path/to/Content --library-dir mod/reanim\n"
        ),
    )
    parser.add_argument("--host", default="127.0.0.1", help="监听地址（默认 127.0.0.1）")
    parser.add_argument("--port", type=int, default=8765, help="监听端口（默认 8765）")
    parser.add_argument("--content", help="Content 根目录（默认自动定位 DX_PC Release 输出）")
    parser.add_argument("--atlas-cs", help="AtlasResources_480x800.cs 路径")
    parser.add_argument("--images", help="images/480x800 目录（默认 <content>/images/480x800）")
    parser.add_argument(
        "--library-dir",
        action="append",
        metavar="DIR",
        help="额外资源库目录（可重复指定，列出其中的 .xnb/.reanim/.compiled）",
    )
    parser.add_argument("--open", action="store_true", help="启动后自动打开默认浏览器")
    return parser.parse_args(argv)


def main(argv: Optional[Sequence[str]] = None) -> int:
    args = parse_args(argv)
    try:
        ctx = build_context(args)
    except ParseError as exc:
        print("错误: %s" % exc, file=sys.stderr)
        return 1

    try:
        server = ViewerHTTPServer((args.host, args.port), ctx)
    except OSError as exc:
        print("错误: 无法监听 %s:%d: %s" % (args.host, args.port, exc), file=sys.stderr)
        return 1

    actual_port = server.server_address[1]
    display_host = "127.0.0.1" if args.host in ("0.0.0.0", "") else args.host
    url = "http://%s:%d/" % (display_host, actual_port)
    atlas = ctx.load_atlas()
    library = ctx.library_payload()
    file_count = sum(len(g["files"]) for g in library["groups"])
    print("PvZ Reanim Viewer")
    print("  界面:   %s" % url)
    print("  图集:   %d 个图像 / %d 页（可用 %d 页）" % (
        atlas["stats"]["images"],
        atlas["stats"]["pages"],
        atlas["stats"]["availablePages"],
    ))
    print("  资源库: %d 个文件 / %d 组" % (file_count, len(library["groups"])))
    print("  按 Ctrl+C 停止。")
    if args.open:
        threading.Timer(0.35, lambda: webbrowser.open(url)).start()
    try:
        server.serve_forever(poll_interval=0.25)
    except KeyboardInterrupt:
        print("\n已停止。")
    finally:
        server.server_close()
    return 0


if __name__ == "__main__":
    sys.exit(main())
