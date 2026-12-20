using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using Sexy.TodLib;

namespace Lawn.Modding
{
	internal static class ModLegacyReanimSelfTest
	{
		private const string Owner = "legacy_reanim_selftest";
		private const float Missing = -10000f;

		internal const string SampleRawXml =
			"<doScale>0</doScale>\n<fps>15</fps>\n<track>\n<name>anim_body</name>\n" +
			"<t><x>5</x><y>-6</y><sx>2</sx><f>0</f><a>0.8</a><i>IMAGE_RAWBODY</i></t>\n" +
			"<t><y>-12</y><a>0.4</a><text>Hello & Hi</text><font>FONT_HOUSEOFTERROR16</font></t>\n" +
			"</track>\n<track>\n<name>glow</name>\n<t><sx>0.5</sx><sy>0.5</sy><a>0.25</a><i>IMAGE_RAWGLOW</i></t>\n</track>\n";

		private static void U32(Stream s, uint v) { s.Write(BitConverter.GetBytes(v), 0, 4); }
		private static void F32(Stream s, float v) { s.Write(BitConverter.GetBytes(v), 0, 4); }
		private static void RawString(Stream s, string text)
		{
			byte[] b = Encoding.UTF8.GetBytes(text ?? string.Empty); U32(s, (uint)b.Length); s.Write(b, 0, b.Length);
		}

		private static uint Adler32(byte[] data)
		{
			uint a = 1, b = 0;
			for (int i = 0; i < data.Length; i++) { a = (a + data[i]) % 65521; b = (b + a) % 65521; }
			return (b << 16) | a;
		}

		internal static byte[] BuildRawCompiledPayload()
		{
			using (MemoryStream ms = new MemoryStream())
			{
				U32(ms, 0xB393B4C0u); U32(ms, 0); U32(ms, 2); F32(ms, 12f); U32(ms, 0); U32(ms, 12);
				// 两条轨道头：各 12 字节，第二帧数 1
				U32(ms, 0); U32(ms, 0); U32(ms, 2);
				U32(ms, 0); U32(ms, 0); U32(ms, 1);
				// 轨道 anim_body
				RawString(ms, "anim_body"); U32(ms, 44);
				// frame0: x 缺省(-10000) -> 默认0；y20；sx2；alpha0.5；其余缺省
				foreach (float v in new[] { Missing, 20f, Missing, Missing, 2f, Missing, Missing, 0.5f }) F32(ms, v); ms.Write(new byte[12], 0, 12);
				// frame1: x30，其余缺省继承；alpha1；f=-1 明确隐藏
				foreach (float v in new[] { 30f, Missing, Missing, Missing, Missing, Missing, -1f, 1f }) F32(ms, v); ms.Write(new byte[12], 0, 12);
				// 三组字符串按帧排列；空字符串继承上一帧
				RawString(ms, "IMAGE_TEST"); RawString(ms, "");           // image
				RawString(ms, ""); RawString(ms, "");                     // font
				RawString(ms, "Hi"); RawString(ms, "");                   // text
				// 轨道 glow
				RawString(ms, "glow"); U32(ms, 44);
				foreach (float v in new[] { 8f, -2f, 0f, 0f, 1f, 1f, 3f, 1f }) F32(ms, v); ms.Write(new byte[12], 0, 12);
				RawString(ms, "IMAGE_GLOW"); RawString(ms, "FONT_X"); RawString(ms, "");
				return ms.ToArray();
			}
		}

		internal static byte[] BuildZlib(byte[] payload)
		{
			byte[] deflated;
			using (MemoryStream output = new MemoryStream())
			{
				using (DeflateStream ds = new DeflateStream(output, CompressionLevel.Optimal, true)) ds.Write(payload, 0, payload.Length);
				deflated = output.ToArray();
			}
			using (MemoryStream z = new MemoryStream())
			{
				z.WriteByte(0x78); z.WriteByte(0x9C); z.Write(deflated, 0, deflated.Length);
				uint adler = Adler32(payload); z.WriteByte((byte)(adler >> 24)); z.WriteByte((byte)(adler >> 16)); z.WriteByte((byte)(adler >> 8)); z.WriteByte((byte)adler);
				return z.ToArray();
			}
		}

		internal static byte[] BuildPcCompiled()
		{
			byte[] payload = BuildRawCompiledPayload(); byte[] z = BuildZlib(payload);
			using (MemoryStream ms = new MemoryStream())
			{
				U32(ms, 0xDEADFED4u); U32(ms, (uint)payload.Length); ms.Write(z, 0, z.Length);
				return ms.ToArray();
			}
		}

		internal static byte[] BuildRawXmlBytes() { return new UTF8Encoding(false).GetBytes(SampleRawXml); }

		internal static bool Run(StringBuilder theReport)
		{
			int passed = 0, failed = 0; string fail = null;
			Action<bool, string> Expect = (ok, name) => { if (ok) passed++; else { failed++; fail = (fail == null ? string.Empty : fail + ", ") + name; } };
			string ownerRoot = Path.Combine(ModLoader.ModsDirectory ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Mods"), Owner);
			Queue<string> failures = new Queue<string>();
			try
			{
				// ---- 1) Raw .reanim XML (PopStudio-style bare tags, bare & in text, carry-forward) ----
				ReanimatorDefinition rawEngine; List<ModReanimTrackDef> rawSource;
				ModLegacyReanim.Parse(BuildRawXmlBytes(), ".reanim", out rawEngine, out rawSource);
				ReanimatorTransform r0 = rawEngine.mTracks[0].mTransforms[0];
				ReanimatorTransform r1 = rawEngine.mTracks[0].mTransforms[1];
				ReanimatorTransform r2 = rawEngine.mTracks[1].mTransforms[0];
				Expect(Math.Abs(rawEngine.mFPS - 15f) < 0.001f && rawEngine.mTrackCount == 2 && rawEngine.mTracks[0].mName == "anim_body" && rawSource[0].Frames.Count == 2,
					"raw XML header/tracks");
				Expect(r0.mTransX == 5f && r0.mTransY == -6f && r0.mScaleX == 2f && r0.mScaleY == 1f && Math.Abs(r0.mAlpha - 0.8f) < 0.001f && r0.mImageName == "IMAGE_RAWBODY" && r0.mFrame == 0f,
					"raw XML frame0 transform/image");
				Expect(r1.mTransX == 5f && r1.mTransY == -12f && r1.mScaleX == 2f && Math.Abs(r1.mAlpha - 0.4f) < 0.001f && r1.mImageName == "IMAGE_RAWBODY" && r1.mText == "Hello & Hi" && r1.mFontName == "FONT_HOUSEOFTERROR16",
					"raw XML omitted fields inherit + bare ampersand text");
				Expect(r2.mScaleX == 0.5f && r2.mScaleY == 0.5f && Math.Abs(r2.mAlpha - 0.25f) < 0.001f && r2.mImageName == "IMAGE_RAWGLOW" && rawSource[1].Name == "glow",
					"raw XML second track");
				// 真实原版 compiled 数据包含重复轨道名（多 attacher/叠层部件）与 >100 轨道（TreeOfWisdom 109）；legacy 必须保留原样。
				StringBuilder many = new StringBuilder("<fps>12</fps>\n");
				for (int i = 0; i < 109; i++)
				{
					many.Append("<track><name>").Append(i == 108 ? "track_0" : "track_" + i).Append("</name><t><i>IMAGE_X</i></t></track>\n");
				}
				ReanimatorDefinition manyEngine; List<ModReanimTrackDef> manySource;
				ModLegacyReanim.Parse(Encoding.UTF8.GetBytes(many.ToString()), ".reanim", out manyEngine, out manySource);
				Expect(manyEngine.mTrackCount == 109 && manyEngine.mTracks.Length == 109 && manySource.Count == 109 && manyEngine.mTracks[0].mName == "track_0" && manyEngine.mTracks[108].mName == "track_0",
					"legacy preserves duplicate track names and >100 tracks (native track instances grow dynamically)");

				// ---- 2) PC compiled binary compressed / uncompressed ----
				byte[] payload = BuildRawCompiledPayload(); byte[] compiled = BuildPcCompiled();
				ReanimatorDefinition cEngine; List<ModReanimTrackDef> cSource;
				ModLegacyReanim.Parse(compiled, ".reanim.compiled", out cEngine, out cSource);
				ReanimatorTransform c0 = cEngine.mTracks[0].mTransforms[0];
				ReanimatorTransform c1 = cEngine.mTracks[0].mTransforms[1];
				ReanimatorTransform c2 = cEngine.mTracks[1].mTransforms[0];
				Expect(Math.Abs(cEngine.mFPS - 12f) < 0.001f && cEngine.mTrackCount == 2 && cEngine.mTracks[0].mName == "anim_body" && cEngine.mTracks[0].mTransformCount == 2 && cEngine.mTracks[1].mTransformCount == 1,
					"compiled header/tracks");
				Expect(c0.mTransX == 0f && c0.mTransY == 20f && c0.mScaleX == 2f && c0.mScaleY == 1f && Math.Abs(c0.mAlpha - 0.5f) < 0.001f && c0.mImageName == "IMAGE_TEST" && c0.mFrame == 0f,
					"compiled missing sentinel defaults/inherit");
				Expect(c1.mTransX == 30f && c1.mTransY == 20f && c1.mScaleX == 2f && Math.Abs(c1.mAlpha - 1f) < 0.001f && c1.mFrame == -1f && c1.mImageName == "IMAGE_TEST" && c1.mText == "Hi",
					"compiled previous-frame value/string inherit + explicit f=-1");
				Expect(c2.mFrame == 3f && c2.mImageName == "IMAGE_GLOW" && c2.mFontName == "FONT_X" && c2.mTransX == 8f && c2.mAlpha == 1f && cSource[0].Frames[1].Frame == -1f,
					"compiled cel frame/font/source metadata");
				ReanimatorDefinition uEngine; List<ModReanimTrackDef> uSource;
				ModLegacyReanim.Parse(payload, ".reanim.compiled", out uEngine, out uSource);
				Expect(uEngine.mTracks[0].mTransforms[1].mTransY == 20f && uEngine.mFPS == 12f, "compiled raw uncompressed 0xB393B4C0 payload");
				bool truncated = false, badSchema = false, badChecksum = false, badExt = false;
				try { ModLegacyReanim.Parse(compiled, ".xnb", out cEngine, out cSource); } catch (ArgumentException) { badExt = true; }
				try { ModLegacyReanim.Parse(new byte[] { 1, 2, 3, 4 }, ".reanim.compiled", out cEngine, out cSource); } catch (ArgumentException) { truncated = true; }
				byte[] badSchemaBytes = BuildPcCompiled(); byte[] badPayload = BuildRawCompiledPayload(); badPayload[0] = 0x41; badSchemaBytes = WrapCompiled(badPayload);
				try { ModLegacyReanim.Parse(badSchemaBytes, ".reanim.compiled", out cEngine, out cSource); } catch (ArgumentException) { badSchema = true; }
				byte[] corrupt = (byte[])compiled.Clone(); corrupt[corrupt.Length - 1] ^= 0x5A;
				try { ModLegacyReanim.Parse(corrupt, ".reanim.compiled", out cEngine, out cSource); } catch (ArgumentException) { badChecksum = true; }
				Expect(badExt && truncated && badSchema && badChecksum, "compiled malformed extension/header/schema/checksum rejected");
				Expect(!ModLegacyReanim.IsLegacyExtension(".reanim.complicated") && !ModLegacyReanim.IsLegacyExtension(".complicated") && !ModLegacyReanim.IsLegacyExtension(".compiled"),
					"only documented .reanim and .reanim.compiled suffixes accepted (no mistyped aliases)");

				// ---- 3) MOD file registration / loaders / lifecycle ----
				if (Directory.Exists(ownerRoot)) Directory.Delete(ownerRoot, true);
				string folder = Path.Combine(ownerRoot, "art", "reanim"); Directory.CreateDirectory(folder);
				File.WriteAllBytes(Path.Combine(folder, "RawAnim.reanim"), BuildRawXmlBytes());
				File.WriteAllBytes(Path.Combine(folder, "CompiledAnim.reanim.compiled"), compiled);
				File.WriteAllBytes(Path.Combine(folder, "SecondAnim.reanim.compiled"), compiled);
				using (ModContext.Activate(new ModOwner(Owner, "LegacyReanimSelfTest", typeof(ModLegacyReanimSelfTest).Assembly)))
				{
					ModReanimDefinition dry = ModReanimRegistry.RegisterReanimFromFile("RawAnim.reanim", "raw_single", true);
					Expect(!dry.IsActive && dry.NamespacedId == Owner + ":raw_single" && dry.Fps == 15 && dry.XnbPath == "art/reanim/RawAnim.reanim" && dry.Tracks.Count == 2 && dry.Tracks[0].Name == "anim_body",
						"RegisterReanimFromFile dry-run raw");
					ModReanimDefinition[] nativeDry = ModReanimRegistry.LoadNativeReanimFiles(true);
					Expect(nativeDry.Length == 3 && !nativeDry[0].IsActive && !nativeDry[1].IsActive && !nativeDry[2].IsActive, "LoadNativeReanimFiles dry-run enumerates 3");
					ModReanimDefinition[] loaded = ModReanimRegistry.LoadNativeReanimFiles();
					Expect(loaded.Length == 3 && loaded[0].NamespacedId == Owner + ":CompiledAnim" && loaded[1].NamespacedId == Owner + ":RawAnim" && loaded[2].NamespacedId == Owner + ":SecondAnim"
						&& loaded[0].IsActive && loaded[0].Fps == 12 && loaded[1].Fps == 15 && loaded[1].Tracks[0].Name == "anim_body",
						"LoadNativeReanimFiles registers legacy files with compound suffix ids");
					ModReanimDefinition[] again = ModReanimRegistry.LoadNativeReanimFiles();
					Expect(ReferenceEquals(again[0], loaded[0]) && ReferenceEquals(again[1], loaded[1]) && ReferenceEquals(again[2], loaded[2]), "native legacy idempotent reload");
					ModReanimDefinition generic = ModReanimRegistry.RegisterReanimFromFile("RawAnim.reanim");
					Expect(ReferenceEquals(generic, loaded[1]), "RegisterReanimFromFile generic idempotent existing");
					bool conflict = false;
					File.WriteAllBytes(Path.Combine(folder, "RawAnim.reanim"), Encoding.UTF8.GetBytes(((string)SampleRawXml).Replace("<fps>15</fps>", "<fps>20</fps>")));
					try { ModReanimRegistry.LoadNativeReanimFiles(); } catch (ArgumentException) { conflict = true; }
					Expect(conflict && ReferenceEquals(ModReanimRegistry.GetReanimById("RawAnim"), loaded[1]), "native legacy changed content conflict protected");
					Expect(ModReanimRegistry.UnregisterReanim("SecondAnim") && ModReanimRegistry.GetReanimById("SecondAnim") == null, "unregister second compiled definition");
					ModReanimRegistry.RemoveReanimsByOwner(Owner);
				}
			}
			catch (Exception ex) { failed++; fail = "exception: " + ex.GetType().Name + ": " + ex.Message; }
			finally
			{
				try { ModReanimRegistry.RemoveReanimsByOwner(Owner); } catch { }
				try { if (Directory.Exists(ownerRoot)) Directory.Delete(ownerRoot, true); } catch { }
			}
			theReport.AppendLine("原生 reanim / reanim.compiled 格式自检: " + (failed == 0 ? "通过" : "失败！") + " (" + passed + " passed, " + failed + " failed)" + (fail != null ? " [" + fail + "]" : "（原始XML解析与继承/裸&文本 / PC DefMap压缩与裸payload解析 / .reanim.compiled复合后缀 / 拼错后缀拒绝 / 缺失哨兵与字符串继承/f=-1 / 损坏校验拒绝 / MOD单文件与批量注册加载/幂等冲突注销）"));
			return failed == 0;
		}

		private static byte[] WrapCompiled(byte[] payload)
		{
			byte[] z = BuildZlib(payload);
			using (MemoryStream ms = new MemoryStream())
			{
				U32(ms, 0xDEADFED4u); U32(ms, (uint)payload.Length); ms.Write(z, 0, z.Length); return ms.ToArray();
			}
		}
	}
}
