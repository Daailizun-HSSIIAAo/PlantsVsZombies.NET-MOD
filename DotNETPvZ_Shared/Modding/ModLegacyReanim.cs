using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using Sexy.TodLib;

namespace Lawn.Modding
{
	/// <summary>
	/// Community PvZ1 legacy reanimation readers:
	///  - raw .reanim XML (doScale/fps/track/t/field tags, optional omitted values inherit previous frame);
	///  - PC .reanim.compiled / .reanim.complicated binary (0xDEADFED4 + zlib + 0xB393B4C0 DefMap schema).
	/// Both become the same native ReanimatorDefinition used by the parallel MOD reanimation channel.
	/// </summary>
	internal static class ModLegacyReanim
	{
		private const uint CompiledCookie = 0xDEADFED4u;
		private const uint CompiledSchema = 0xB393B4C0u;
		private const float Missing = -10000f;
		private const int MaxTracks = 100;
		private const int MaxFramesPerTrack = 4096;
		private const int MaxStringBytes = 1024 * 1024;
		private const int MaxPayloadBytes = 64 * 1024 * 1024;
		private const float MaxDurationSeconds = 60f;

		private static readonly float[] DefaultValues = { 0f, 0f, 0f, 0f, 1f, 1f, 0f, 1f };

		private sealed class RawFrame
		{
			public float[] Values = new float[8];
			public bool[] Has = new bool[8];
			public string Image, Font, Text;
			public bool HasImage, HasFont, HasText;
		}

		private sealed class RawTrack
		{
			public string Name;
			public List<RawFrame> Frames = new List<RawFrame>();
		}

		internal static bool IsLegacyExtension(string ext)
		{
			ext = (ext ?? string.Empty).ToLowerInvariant();
			return ext == ".reanim" || ext == ".reanim.compiled" || ext == ".reanim.complicated" || ext == ".compiled" || ext == ".complicated";
		}

		internal static void Parse(byte[] theBytes, string theExtension, out ReanimatorDefinition theEngine, out List<ModReanimTrackDef> theSource)
		{
			if (theBytes == null || theBytes.Length == 0) throw new ArgumentException("reanimation file is empty");
			string ext = (theExtension ?? string.Empty).ToLowerInvariant();
			if (ext == ".reanim")
			{
				string text = DecodeText(theBytes).TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
				if (text.StartsWith("<", StringComparison.Ordinal))
				{
					RawTrack[] tracks; float fps; sbyte doScale;
					ParseRawXml(text, out fps, out doScale, out tracks);
					BuildRawEngine(fps, doScale, tracks, out theEngine, out theSource);
					return;
				}
				ParseCompiled(theBytes, out theEngine, out theSource);
				return;
			}
			if (ext == ".reanim.compiled" || ext == ".reanim.complicated" || ext == ".compiled" || ext == ".complicated")
			{
				ParseCompiled(theBytes, out theEngine, out theSource);
				return;
			}
			throw new ArgumentException("unsupported legacy reanimation extension: " + theExtension);
		}

		private static string DecodeText(byte[] bytes)
		{
			try
			{
				using (StreamReader sr = new StreamReader(new MemoryStream(bytes), new UTF8Encoding(false, true), true)) return sr.ReadToEnd();
			}
			catch (Exception ex) { throw new ArgumentException("raw .reanim is not valid UTF-8/UTF-16 text XML: " + ex.Message, ex); }
		}

		private static float ParseFloat(string text, string field, string where)
		{
			float v;
			if (string.IsNullOrWhiteSpace(text)) throw new ArgumentException("raw .reanim " + where + ": empty <" + field + ">");
			if (!float.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v))
				throw new ArgumentException("raw .reanim " + where + ": invalid number for <" + field + ">: " + text);
			if (float.IsNaN(v) || float.IsInfinity(v)) throw new ArgumentException("raw .reanim " + where + ": non-finite <" + field + ">");
			return v;
		}

		private static void ParseRawXml(string text, out float fps, out sbyte doScale, out RawTrack[] tracks)
		{
			// PopStudio raw XML has no root/XML declaration: multiple top-level tags. Accept an existing <root> wrapper too.
			string xmlText = text;
			if (xmlText.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase))
			{
				int end = xmlText.IndexOf("?>", StringComparison.Ordinal);
				if (end < 0) throw new ArgumentException("raw .reanim: malformed XML declaration");
				xmlText = xmlText.Substring(end + 2).TrimStart();
			}
			if (!(xmlText.StartsWith("<root", StringComparison.OrdinalIgnoreCase) || xmlText.StartsWith("<reanim", StringComparison.OrdinalIgnoreCase)))
			{
				// PopStudio 的原始 XML 编码会把文本原样写出；允许裸 &（不是实体的 &）以兼容社区导出。
				xmlText = Regex.Replace(xmlText, "&(?!(?:amp|lt|gt|quot|apos|#\\d+|#x[0-9a-fA-F]+);)", "&amp;");
				xmlText = "<root>" + xmlText + "</root>";
			}
			XmlDocument doc = new XmlDocument();
			doc.XmlResolver = null;
			try { doc.LoadXml(xmlText); }
			catch (XmlException ex) { throw new ArgumentException("raw .reanim: XML syntax error: " + ex.Message, ex); }
			XmlElement root = doc.DocumentElement;
			if (root == null) throw new ArgumentException("raw .reanim: empty XML");
			fps = float.NaN;
			float scale = 0f;
			List<RawTrack> rawTracks = new List<RawTrack>();
			foreach (XmlNode top in root.ChildNodes)
			{
				if (top.NodeType != XmlNodeType.Element) continue;
				string name = top.Name.ToLowerInvariant();
				if (name == "doscale") { scale = ParseFloat(top.InnerText, "doScale", "root"); }
				else if (name == "fps") { fps = ParseFloat(top.InnerText, "fps", "root"); }
				else if (name == "track")
				{
					RawTrack track = new RawTrack();
					bool hasName = false;
					foreach (XmlNode child in top.ChildNodes)
					{
						if (child.NodeType != XmlNodeType.Element) continue;
						string cn = child.Name.ToLowerInvariant();
						if (cn == "name") { if (hasName) throw new ArgumentException("raw .reanim: duplicate <name> in track " + rawTracks.Count); track.Name = (child.InnerText ?? string.Empty).Trim(); hasName = true; }
						else if (cn == "t")
						{
							RawFrame f = new RawFrame();
							foreach (XmlNode fn in child.ChildNodes)
							{
								if (fn.NodeType != XmlNodeType.Element) continue;
								string field = fn.Name.ToLowerInvariant();
								switch (field)
								{
									case "x": f.Values[0] = ParseFloat(fn.InnerText, field, "track " + rawTracks.Count + " frame " + track.Frames.Count); f.Has[0] = true; break;
									case "y": f.Values[1] = ParseFloat(fn.InnerText, field, "track " + rawTracks.Count + " frame " + track.Frames.Count); f.Has[1] = true; break;
									case "kx": f.Values[2] = ParseFloat(fn.InnerText, field, "track " + rawTracks.Count + " frame " + track.Frames.Count); f.Has[2] = true; break;
									case "ky": f.Values[3] = ParseFloat(fn.InnerText, field, "track " + rawTracks.Count + " frame " + track.Frames.Count); f.Has[3] = true; break;
									case "sx": f.Values[4] = ParseFloat(fn.InnerText, field, "track " + rawTracks.Count + " frame " + track.Frames.Count); f.Has[4] = true; break;
									case "sy": f.Values[5] = ParseFloat(fn.InnerText, field, "track " + rawTracks.Count + " frame " + track.Frames.Count); f.Has[5] = true; break;
									case "f": f.Values[6] = ParseFloat(fn.InnerText, field, "track " + rawTracks.Count + " frame " + track.Frames.Count); f.Has[6] = true; break;
									case "a": f.Values[7] = ParseFloat(fn.InnerText, field, "track " + rawTracks.Count + " frame " + track.Frames.Count); f.Has[7] = true; break;
									case "i": case "image": f.Image = fn.InnerText ?? string.Empty; f.HasImage = true; break;
									case "font": f.Font = fn.InnerText ?? string.Empty; f.HasFont = true; break;
									case "text": f.Text = fn.InnerText ?? string.Empty; f.HasText = true; break;
									case "resource": case "resource2": case "i2": case "ipath": case "i2path":
										if (!string.IsNullOrEmpty(fn.InnerText)) throw new ArgumentException("raw .reanim: TV-only <" + field + "> resource path is not supported");
										break;
									default: throw new ArgumentException("raw .reanim: unknown transform field <" + fn.Name + ">");
								}
							}
							track.Frames.Add(f);
						}
						else throw new ArgumentException("raw .reanim: unknown track element <" + child.Name + ">");
					}
					if (!hasName || string.IsNullOrEmpty(track.Name)) throw new ArgumentException("raw .reanim: track " + rawTracks.Count + " has no <name>");
					rawTracks.Add(track);
				}
				else if (name == "meta" || name == "metadata") { /* optional authoring metadata ignored */ }
				else throw new ArgumentException("raw .reanim: unknown top-level element <" + top.Name + ">");
			}
			if (float.IsNaN(fps)) throw new ArgumentException("raw .reanim: missing <fps>");
			doScale = (sbyte)Math.Max(sbyte.MinValue, Math.Min(sbyte.MaxValue, scale));
			tracks = rawTracks.ToArray();
		}

		private static void ValidateHeader(float fps, int trackCount)
		{
			if (!(fps > 0f && fps <= 240f) || float.IsNaN(fps) || float.IsInfinity(fps)) throw new ArgumentException("reanim fps must be in (0,240]");
			if (trackCount < 1 || trackCount > MaxTracks) throw new ArgumentException("reanim track count " + trackCount + " is outside 1.." + MaxTracks);
		}

		private static void ValidateTracks(IList<RawTrack> tracks, float fps)
		{
			HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			for (int i = 0; i < tracks.Count; i++)
			{
				RawTrack t = tracks[i];
				if (t == null) throw new ArgumentException("reanim track " + i + " is null");
				string name = (t.Name ?? string.Empty).Trim(); t.Name = name;
				if (name.Length == 0) throw new ArgumentException("reanim track " + i + " name is empty");
				if (!names.Add(name)) throw new ArgumentException("reanim duplicate track name '" + name + "'");
				if (t.Frames == null || t.Frames.Count < 1 || t.Frames.Count > MaxFramesPerTrack) throw new ArgumentException("reanim track '" + name + "' frame count outside 1.." + MaxFramesPerTrack);
				if ((float)((double)t.Frames.Count / fps) > MaxDurationSeconds + 0.0001f) throw new ArgumentException("reanim track '" + name + "' exceeds " + MaxDurationSeconds + " seconds");
			}
		}

		private static void BuildRawEngine(float fps, sbyte doScale, RawTrack[] tracks, out ReanimatorDefinition engine, out List<ModReanimTrackDef> source)
		{
			ValidateHeader(fps, tracks.Length);
			ValidateTracks(tracks, fps);
			ReanimatorTrack[] engineTracks = new ReanimatorTrack[tracks.Length];
			source = new List<ModReanimTrackDef>();
			for (int t = 0; t < tracks.Length; t++)
			{
				RawTrack raw = tracks[t];
				ReanimatorTrack et = new ReanimatorTrack(raw.Name, raw.Frames.Count);
				ModReanimTrackDef meta = new ModReanimTrackDef { Name = raw.Name };
				float[] prev = (float[])DefaultValues.Clone();
				string prevImage = string.Empty, prevFont = string.Empty, prevText = string.Empty;
				for (int i = 0; i < raw.Frames.Count; i++)
				{
					RawFrame rf = raw.Frames[i];
					float[] v = new float[8];
					for (int k = 0; k < 8; k++) { v[k] = rf.Has[k] ? rf.Values[k] : prev[k]; prev[k] = v[k]; }
					string image = rf.HasImage ? (rf.Image ?? string.Empty) : prevImage; prevImage = image;
					string font = rf.HasFont ? (rf.Font ?? string.Empty) : prevFont; prevFont = font;
					string text = rf.HasText ? (rf.Text ?? string.Empty) : prevText; prevText = text;
					float x = v[0], y = v[1];
					if (doScale != 0 && x != Missing) x = Sexy.Constants.InvertAndScale(x);
					if (doScale != 0 && y != Missing) y = Sexy.Constants.InvertAndScale(y);
					et.mTransforms[i] = MakeTransform(x, y, v[2], v[3], v[4], v[5], v[6], v[7], image, font, text);
					meta.Frames.Add(MakeMeta(1f / fps, x, y, v, image, font, text));
				}
				engineTracks[t] = et; source.Add(meta);
			}
			engine = Finish(engineTracks, fps);
		}

		private static ReanimatorTransform MakeTransform(float x, float y, float kx, float ky, float sx, float sy, float f, float a, string image, string font, string text)
		{
			ReanimatorTransform tx = new ReanimatorTransform();
			tx.mTransX = x; tx.mTransY = y; tx.mSkewX = kx; tx.mSkewY = ky; tx.mScaleX = sx; tx.mScaleY = sy; tx.mAlpha = a; tx.mFrame = f;
			tx.mSkewXCos = (float)Math.Cos(kx * -(double)TodCommon.DEG_TO_RAD); tx.mSkewXSin = (float)Math.Sin(kx * -(double)TodCommon.DEG_TO_RAD);
			tx.mSkewYCos = (float)Math.Cos(ky * -(double)TodCommon.DEG_TO_RAD); tx.mSkewYSin = (float)Math.Sin(ky * -(double)TodCommon.DEG_TO_RAD);
			tx.mImageName = image ?? string.Empty; tx.mFontName = font ?? string.Empty; tx.mText = text ?? string.Empty;
			return tx;
		}

		private static ModReanimFrame MakeMeta(float duration, float x, float y, float[] v, string image, string font, string text)
		{
			return new ModReanimFrame
			{
				Duration = duration, X = x, Y = y, SkewX = v[2], SkewY = v[3], ScaleX = v[4], ScaleY = v[5], Frame = v[6], Alpha = v[7],
				ImageId = image ?? string.Empty, FontId = font ?? string.Empty, Text = text ?? string.Empty
			};
		}

		private static ReanimatorDefinition Finish(ReanimatorTrack[] tracks, float fps)
		{
			ReanimatorDefinition engine = new ReanimatorDefinition();
			engine.mFPS = fps; engine.mTrackCount = (short)tracks.Length; engine.mTracks = tracks;
			return engine;
		}

		// ---------- PC compiled binary ----------
		private sealed class Cursor
		{
			private readonly byte[] mData;
			private int mPos;
			public Cursor(byte[] data) { this.mData = data; this.mPos = 0; }
			public int Position { get { return this.mPos; } }
			public int Remaining { get { return this.mData.Length - this.mPos; } }
			public void Take(int count) { if (count < 0 || count > this.Remaining) throw new ArgumentException("compiled reanim: truncated payload at byte " + this.mPos); this.mPos += count; }
			public uint U32() { if (this.Remaining < 4) throw new ArgumentException("compiled reanim: truncated u32 at byte " + this.mPos); uint v = (uint)(this.mData[this.mPos] | this.mData[this.mPos + 1] << 8 | this.mData[this.mPos + 2] << 16 | this.mData[this.mPos + 3] << 24); this.mPos += 4; return v; }
			public float F32() { return BitConverter.ToSingle(BitConverter.GetBytes(this.U32()), 0); }
			public string String()
			{
				uint len = this.U32();
				if (len > MaxStringBytes) throw new ArgumentException("compiled reanim: string exceeds " + MaxStringBytes + " bytes");
				if (len > (uint)this.Remaining) throw new ArgumentException("compiled reanim: truncated string at byte " + this.mPos);
				string s = new UTF8Encoding(false, true).GetString(this.mData, this.mPos, (int)len); this.mPos += (int)len; return s;
			}
		}

		private static byte[] InflateZlib(byte[] compressed, uint expected)
		{
			if (expected == 0 || expected > MaxPayloadBytes) throw new ArgumentException("compiled reanim: invalid declared payload size " + expected);
			if (compressed.Length < 6) throw new ArgumentException("compiled reanim: truncated zlib stream");
			if ((compressed[0] & 0x0F) != 8 || ((compressed[0] << 8) + compressed[1]) % 31 != 0) throw new ArgumentException("compiled reanim: invalid zlib header");
			int bodyLength = compressed.Length - 2;
			byte[] result = new byte[expected];
			int total = 0;
			try
			{
				using (MemoryStream input = new MemoryStream(compressed, 2, bodyLength, false))
				using (DeflateStream deflate = new DeflateStream(input, CompressionMode.Decompress))
				{
					while (total < (int)expected)
					{
						int read = deflate.Read(result, total, (int)expected - total);
						if (read <= 0) break;
						total += read;
					}
					// 尝试再读 1 字节，检测声明长度小于实际解压数据的情况。
					if (total == (int)expected && deflate.Read(new byte[1], 0, 1) > 0) throw new ArgumentException("compiled reanim: decoded payload exceeds declared size");
				}
			}
			catch (ArgumentException) { throw; }
			catch (Exception ex) { throw new ArgumentException("compiled reanim: invalid zlib stream: " + ex.Message, ex); }
			if (total != (int)expected) throw new ArgumentException("compiled reanim: declared payload size " + expected + " differs from decoded " + total);
			// 校验 zlib Adler-32（最后 4 字节大端），并拒绝尾部扩展/垃圾。
			if (compressed.Length < 6) throw new ArgumentException("compiled reanim: truncated zlib checksum");
			uint a = 1, b = 0;
			for (int i = 0; i < result.Length; i++) { a = (a + result[i]) % 65521; b = (b + a) % 65521; }
			uint adler = (b << 16) | a;
			int tail = compressed.Length - 4;
			uint stored = (uint)(compressed[tail] << 24 | compressed[tail + 1] << 16 | compressed[tail + 2] << 8 | compressed[tail + 3]);
			if (adler != stored) throw new ArgumentException("compiled reanim: zlib checksum mismatch (truncated data or unsupported enhanced/other platform trailer)");
			return result;
		}

		private static void ParseCompiled(byte[] input, out ReanimatorDefinition engine, out List<ModReanimTrackDef> source)
		{
			byte[] payload;
			if (input.Length >= 4 && BitConverter.ToUInt32(input, 0) == CompiledCookie)
			{
				if (input.Length < 8) throw new ArgumentException("compiled reanim: truncated header");
				uint declared = BitConverter.ToUInt32(input, 4);
				if (declared > MaxPayloadBytes) throw new ArgumentException("compiled reanim: payload exceeds " + MaxPayloadBytes + " bytes");
				byte[] z = new byte[input.Length - 8];
				Buffer.BlockCopy(input, 8, z, 0, z.Length);
				payload = InflateZlib(z, declared);
			}
			else if (input.Length >= 4 && BitConverter.ToUInt32(input, 0) == CompiledSchema)
			{
				if (input.Length > MaxPayloadBytes) throw new ArgumentException("compiled reanim: payload exceeds " + MaxPayloadBytes + " bytes");
				payload = input;
			}
			else throw new ArgumentException("compiled reanim: expected 0xDEADFED4 zlib container or raw 0xB393B4C0 DefMap payload");
			Cursor c = new Cursor(payload);
			uint schema = c.U32();
			if (schema != CompiledSchema) throw new ArgumentException("compiled reanim: unsupported schema 0x" + schema.ToString("X8") + " (expected 0xB393B4C0)");
			c.Take(4);
			uint count = c.U32();
			if (count < 1 || count > MaxTracks) throw new ArgumentException("compiled reanim: track count " + count + " is outside 1.." + MaxTracks);
			float fps = c.F32();
			ValidateHeader(fps, (int)count);
			c.Take(4);
			if (c.U32() != 12) throw new ArgumentException("compiled reanim: unsupported track header size (expected 12)");
			int[] counts = new int[(int)count];
			for (int t = 0; t < counts.Length; t++)
			{
				c.Take(8);
				uint frames = c.U32();
				if (frames < 1 || frames > MaxFramesPerTrack) throw new ArgumentException("compiled reanim: track " + t + " frame count " + frames + " is outside 1.." + MaxFramesPerTrack);
				if ((float)((double)frames / fps) > MaxDurationSeconds + 0.0001f) throw new ArgumentException("compiled reanim: track " + t + " exceeds " + MaxDurationSeconds + " seconds");
				counts[t] = (int)frames;
			}
			RawTrack[] tracks = new RawTrack[counts.Length];
			for (int t = 0; t < counts.Length; t++)
			{
				int frames = counts[t];
				RawTrack track = new RawTrack { Name = c.String() };
				if (c.U32() != 44) throw new ArgumentException("compiled reanim: track '" + track.Name + "' unsupported transform size (expected 44)");
				if ((long)frames * 44 > c.Remaining) throw new ArgumentException("compiled reanim: truncated transform array in track '" + track.Name + "'");
				RawFrame[] rawFrames = new RawFrame[frames];
				for (int i = 0; i < frames; i++)
				{
					RawFrame rf = new RawFrame();
					for (int k = 0; k < 8; k++)
					{
						float value = c.F32();
						if (float.IsNaN(value) || float.IsInfinity(value)) throw new ArgumentException("compiled reanim: non-finite transform value in track '" + track.Name + "' frame " + i);
						rf.Values[k] = value == Missing ? Missing : value;
					}
					c.Take(12);
					rawFrames[i] = rf;
				}
				for (int i = 0; i < frames; i++) rawFrames[i].Image = c.String();
				for (int i = 0; i < frames; i++) rawFrames[i].Font = c.String();
				for (int i = 0; i < frames; i++) rawFrames[i].Text = c.String();
				float[] prev = (float[])DefaultValues.Clone();
				string prevImage = string.Empty, prevFont = string.Empty, prevText = string.Empty;
				for (int i = 0; i < frames; i++)
				{
					RawFrame rf = rawFrames[i];
					for (int k = 0; k < 8; k++) { if (rf.Values[k] == Missing) rf.Values[k] = prev[k]; else prev[k] = rf.Values[k]; }
					rf.Image = string.IsNullOrEmpty(rf.Image) ? prevImage : rf.Image; prevImage = rf.Image;
					rf.Font = string.IsNullOrEmpty(rf.Font) ? prevFont : rf.Font; prevFont = rf.Font;
					rf.Text = string.IsNullOrEmpty(rf.Text) ? prevText : rf.Text; prevText = rf.Text;
					track.Frames.Add(rf);
				}
				tracks[t] = track;
			}
			if (c.Remaining != 0) throw new ArgumentException("compiled reanim: " + c.Remaining + " unconsumed bytes after payload");
			// 已按编译默认值展开 -10000/空字符串继承；再构建统一引擎。
			ValidateTracks(tracks, fps);
			ReanimatorTrack[] engineTracks = new ReanimatorTrack[tracks.Length];
			source = new List<ModReanimTrackDef>();
			for (int t = 0; t < tracks.Length; t++)
			{
				RawTrack track = tracks[t];
				ReanimatorTrack et = new ReanimatorTrack(track.Name, track.Frames.Count);
				ModReanimTrackDef meta = new ModReanimTrackDef { Name = track.Name };
				for (int i = 0; i < track.Frames.Count; i++)
				{
					RawFrame f = track.Frames[i];
					et.mTransforms[i] = MakeTransform(f.Values[0], f.Values[1], f.Values[2], f.Values[3], f.Values[4], f.Values[5], f.Values[6], f.Values[7], f.Image, f.Font, f.Text);
					meta.Frames.Add(MakeMeta(1f / fps, f.Values[0], f.Values[1], f.Values, f.Image, f.Font, f.Text));
				}
				engineTracks[t] = et; source.Add(meta);
			}
			engine = Finish(engineTracks, fps);
		}
	}
}
