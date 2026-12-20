using System;
using System.Collections.Generic;
using System.Text;
using Sexy.TodLib;

namespace Lawn.Modding
{
	/// <summary>Standalone reader for compiled XNB Reanimation assets (ContentTypeReader&lt;ReanimatorDefinition&gt; / ReanimReader, content version 5).</summary>
	internal static class ModReanimXnb
	{
		private sealed class Cursor
		{
			private readonly byte[] mData;
			private int mPos;
			internal Cursor(byte[] theData) { this.mData = theData; this.mPos = 0; }
			internal int Position { get { return this.mPos; } set { this.mPos = value; } }
			internal int Remaining { get { return this.mData.Length - this.mPos; } }
			internal void Require(int theCount)
			{
				if (theCount < 0 || this.mPos < 0 || this.mPos + theCount > this.mData.Length) throw new ArgumentException("XNB reanim: unexpected end of file");
			}
			internal byte U8() { this.Require(1); return this.mData[this.mPos++]; }
			internal int I32() { this.Require(4); int v = BitConverter.ToInt32(this.mData, this.mPos); this.mPos += 4; return v; }
			internal float Single() { this.Require(4); float v = BitConverter.ToSingle(this.mData, this.mPos); this.mPos += 4; return v; }
			internal int SevenBit()
			{
				int result = 0, shift = 0;
				for (int i = 0; i < 5; i++)
				{
					byte b = this.U8();
					result |= (b & 0x7F) << shift;
					if ((b & 0x80) == 0) return result;
					shift += 7;
				}
				throw new ArgumentException("XNB reanim: invalid 7-bit integer");
			}
			internal string XnaString()
			{
				int len = this.SevenBit();
				if (len < 0 || len > 1024 * 1024) throw new ArgumentException("XNB reanim: invalid string length");
				this.Require(len);
				string s = Encoding.UTF8.GetString(this.mData, this.mPos, len);
				this.mPos += len;
				return s;
			}
			internal string RawString()
			{
				int chars = this.I32();
				if (chars < 0 || chars > 1024 * 1024) throw new ArgumentException("XNB reanim: invalid raw string length");
				this.Require(chars * 2);
				char[] buf = new char[chars];
				for (int i = 0; i < chars; i++) { buf[i] = (char)BitConverter.ToUInt16(this.mData, this.mPos); this.mPos += 2; }
				return new string(buf);
			}
		}

		private static bool Finite(float v) { return !float.IsNaN(v) && !float.IsInfinity(v); }

		internal static void ParseNative(byte[] data, out ReanimatorDefinition engine, out List<ModReanimTrackDef> source)
		{
			engine = null; source = null;
			if (data == null || data.Length < 32) throw new ArgumentException("XNB reanim: file is empty or truncated");
			if (data[0] != (byte)'X' || data[1] != (byte)'N' || data[2] != (byte)'B') throw new ArgumentException("XNB reanim: invalid magic (expected XNB)");
			if (data[4] != 5) throw new ArgumentException("XNB reanim: unsupported XNB version " + data[4] + " (expected 5)");
			if ((data[5] & 0x80) != 0) throw new ArgumentException("XNB reanim: compressed XNB payload is not supported");
			int fileSize = BitConverter.ToInt32(data, 6);
			if (fileSize != data.Length) throw new ArgumentException("XNB reanim: header file size " + fileSize + " does not match actual size " + data.Length);
			Cursor c = new Cursor(data);
			c.Position = 10;
			int readerCount = c.SevenBit();
			if (readerCount < 1 || readerCount > 64) throw new ArgumentException("XNB reanim: invalid reader count");
			string[] readers = new string[readerCount];
			for (int i = 0; i < readerCount; i++)
			{
				readers[i] = c.XnaString();
				c.I32(); // reader version
			}
			int sharedCount = c.SevenBit();
			if (sharedCount != 0) throw new ArgumentException("XNB reanim: shared resources are not supported");
			int typeId = c.SevenBit();
			int readerIndex = typeId > 0 ? typeId - 1 : typeId;
			if (readerIndex < 0 || readerIndex >= readers.Length || readers[readerIndex].IndexOf("ReanimReader", StringComparison.OrdinalIgnoreCase) < 0)
				throw new ArgumentException("XNB reanim: root type is not ReanimReader (" + (readerIndex >= 0 && readerIndex < readers.Length ? readers[readerIndex] : "typeId=" + typeId) + ")");

			bool doScale = c.U8() != 0;
			float fps = c.Single();
			if (!Finite(fps) || fps <= 0f || fps > 240f) throw new ArgumentException("XNB reanim: Fps must be in (0,240]");
			int trackCount = c.I32();
			if (trackCount < 1 || trackCount > 100) throw new ArgumentException("XNB reanim: track count must be 1..100");
			ReanimatorDefinition def = new ReanimatorDefinition();
			def.mFPS = fps;
			def.mTrackCount = (short)trackCount;
			def.mTracks = new ReanimatorTrack[trackCount];
			List<ModReanimTrackDef> metaTracks = new List<ModReanimTrackDef>();
			HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			ReanimatorTransform previous = null;
			for (int t = 0; t < trackCount; t++)
			{
				string trackName = c.RawString();
				if (string.IsNullOrWhiteSpace(trackName)) throw new ArgumentException("XNB reanim: empty track name");
				if (!names.Add(trackName)) throw new ArgumentException("XNB reanim: duplicate track name " + trackName);
				int transformCount = c.I32();
				if (transformCount < 1 || transformCount > 4096) throw new ArgumentException("XNB reanim: track '" + trackName + "' transform count must be 1..4096");
				if (transformCount / fps > 60.0 + 0.001) throw new ArgumentException("XNB reanim: track '" + trackName + "' duration exceeds 60 seconds");
				ReanimatorTrack track = new ReanimatorTrack(trackName, transformCount);
				ModReanimTrackDef meta = new ModReanimTrackDef { Name = trackName };
				for (int f = 0; f < transformCount; f++)
				{
					byte opt = c.U8();
					ReanimatorTransform tx;
					if (opt == 0)
					{
						tx = ReanimatorTransform.GetNewReanimatorTransform();
						tx.mFontName = c.RawString();
						tx.mImageName = c.RawString();
						tx.mText = c.RawString();
						tx.mAlpha = c.Single();
						tx.mFrame = c.Single();
						tx.mScaleX = c.Single();
						tx.mScaleY = c.Single();
						tx.mSkewX = c.Single();
						tx.mSkewY = c.Single();
						float num = c.Single();
						float num2 = c.Single();
						if (!Finite(tx.mAlpha) || !Finite(tx.mFrame) || !Finite(tx.mScaleX) || !Finite(tx.mScaleY) || !Finite(tx.mSkewX) || !Finite(tx.mSkewY) || !Finite(num) || !Finite(num2))
							throw new ArgumentException("XNB reanim: non-finite transform value in track '" + trackName + "'");
						if (doScale)
						{
							tx.mTransX = num == ReanimatorXnaHelpers.DEFAULT_FIELD_PLACEHOLDER ? num : Sexy.Constants.InvertAndScale(num);
							tx.mTransY = num2 == ReanimatorXnaHelpers.DEFAULT_FIELD_PLACEHOLDER ? num2 : Sexy.Constants.InvertAndScale(num2);
						}
						else { tx.mTransX = num; tx.mTransY = num2; }
					}
					else if (opt == 1)
					{
						if (previous == null) throw new ArgumentException("XNB reanim: CopyPrevious without previous transform");
						tx = previous;
					}
					else if (opt == 2)
					{
						tx = ReanimatorTransform.GetNewReanimatorTransform();
						tx.mFontName = tx.mImageName = tx.mText = string.Empty;
						tx.mAlpha = tx.mFrame = tx.mScaleX = tx.mScaleY = tx.mSkewX = tx.mSkewY = tx.mSkewXCos = tx.mSkewXSin = tx.mSkewYCos = tx.mSkewYSin = tx.mTransX = tx.mTransY = ReanimatorXnaHelpers.DEFAULT_FIELD_PLACEHOLDER;
					}
					else throw new ArgumentException("XNB reanim: unknown transform optimization tag " + opt);
					previous = tx;
					track.mTransforms[f] = tx;
					meta.Frames.Add(new ModReanimFrame
					{
						Duration = 1f / fps, X = tx.mTransX == ReanimatorXnaHelpers.DEFAULT_FIELD_PLACEHOLDER ? 0f : tx.mTransX, Y = tx.mTransY == ReanimatorXnaHelpers.DEFAULT_FIELD_PLACEHOLDER ? 0f : tx.mTransY,
						ScaleX = tx.mScaleX, ScaleY = tx.mScaleY, SkewX = tx.mSkewX, SkewY = tx.mSkewY, Alpha = tx.mAlpha, Frame = tx.mFrame,
						ImageId = tx.mImageName ?? string.Empty, Text = tx.mText ?? string.Empty, FontId = tx.mFontName ?? string.Empty
					});
				}
				def.mTracks[t] = track;
				metaTracks.Add(meta);
			}
			engine = def; source = metaTracks;
		}
	}
}
