using System;
using System.IO;
using System.Text;
using Sexy.TodLib;

namespace Lawn.Modding
{
	internal static class ModReanimXnbSelfTest
	{
		private const string Owner = "xnb_selftest";

		private static void Write7Bit(Stream s, int v)
		{
			do { byte b = (byte)(v & 0x7F); v >>= 7; if (v != 0) b |= 0x80; s.WriteByte(b); } while (v != 0);
		}
		private static void WriteXnaString(Stream s, string text)
		{
			byte[] b = Encoding.UTF8.GetBytes(text); Write7Bit(s, b.Length); s.Write(b, 0, b.Length);
		}
		private static void WriteRawString(Stream s, string text)
		{
			byte[] b = Encoding.Unicode.GetBytes(text ?? string.Empty); s.Write(BitConverter.GetBytes(b.Length / 2), 0, 4); s.Write(b, 0, b.Length);
		}
		private static void WriteI32(Stream s, int v) { s.Write(BitConverter.GetBytes(v), 0, 4); }
		private static void WriteSingle(Stream s, float v) { s.Write(BitConverter.GetBytes(v), 0, 4); }

		private static byte[] MakeXnb(bool theCompressed = false, bool theBadMagic = false)
		{
			using (MemoryStream ms = new MemoryStream())
			{
				byte[] magic = theBadMagic ? new byte[] { 0x41, 0x42, 0x43, 0x6D } : new byte[] { 0x58, 0x4E, 0x42, 0x6D };
				ms.Write(magic, 0, 4); ms.WriteByte(5); ms.WriteByte((byte)(theCompressed ? 0x80 : 0)); WriteI32(ms, 0);
				Write7Bit(ms, 1); WriteXnaString(ms, "Sexy.TodLib.ReanimReader, LAW"); WriteI32(ms, 0); Write7Bit(ms, 0);
				Write7Bit(ms, 1); ms.WriteByte(0); WriteSingle(ms, 12f); WriteI32(ms, 1);
				WriteRawString(ms, "anim_body"); WriteI32(ms, 2);
				ms.WriteByte(0); WriteRawString(ms, ""); WriteRawString(ms, ""); WriteRawString(ms, "");
				WriteSingle(ms, 1f); WriteSingle(ms, 0f); WriteSingle(ms, 1f); WriteSingle(ms, 1f); WriteSingle(ms, 0f); WriteSingle(ms, 0f); WriteSingle(ms, 12f); WriteSingle(ms, -4f);
				ms.WriteByte(1);
				byte[] data = ms.ToArray();
				byte[] size = BitConverter.GetBytes(data.Length); Buffer.BlockCopy(size, 0, data, 6, 4);
				return data;
			}
		}

		private static byte[] MakeStressXnb()
		{
			using (MemoryStream ms = new MemoryStream())
			{
				ms.Write(new byte[] { 0x58, 0x4E, 0x42, 0x6D }, 0, 4); ms.WriteByte(5); ms.WriteByte(0); WriteI32(ms, 0);
				Write7Bit(ms, 1); WriteXnaString(ms, "Sexy.TodLib.ReanimReader, LAW"); WriteI32(ms, 0); Write7Bit(ms, 0);
				Write7Bit(ms, 1); ms.WriteByte(0); WriteSingle(ms, 1f); WriteI32(ms, 109);
				for (int t = 0; t < 109; t++)
				{
					WriteRawString(ms, t == 108 ? "track_0" : "track_" + t);
					WriteI32(ms, t == 0 ? 4100 : 1);
					int frames = t == 0 ? 4100 : 1;
					for (int f = 0; f < frames; f++) ms.WriteByte(2); // Placeholder transform，每帧至少1字节
				}
				byte[] data = ms.ToArray(); byte[] size = BitConverter.GetBytes(data.Length); Buffer.BlockCopy(size, 0, data, 6, 4); return data;
			}
		}

		internal static bool Run(StringBuilder theReport)
		{
			int passed = 0, failed = 0; string fail = null;
			Action<bool, string> Expect = (ok, name) => { if (ok) passed++; else { failed++; if (fail == null) fail = name; } };
			string ownerRoot = Path.Combine(ModResourceGuard.ModsRoot, Owner);
			string folder = Path.Combine(ownerRoot, "art", "reanim");
			try
			{
				if (Directory.Exists(ownerRoot)) Directory.Delete(ownerRoot, true);
				Directory.CreateDirectory(folder);
				using (ModContext.Activate(new ModOwner(Owner, "XnbSelfTest", typeof(ModReanimXnbSelfTest).Assembly)))
				{
					File.WriteAllBytes(Path.Combine(folder, "sample.xnb"), MakeXnb());
					ModReanimDefinition[] dry = ModReanimRegistry.LoadReanimXnbFiles(true);
					Expect(dry.Length == 1 && dry[0].Id == "sample" && dry[0].NamespacedId == Owner + ":sample" && !dry[0].IsActive && dry[0].XnbPath == "art/reanim/sample.xnb" && dry[0].Fps == 12 && dry[0].Tracks.Count == 1 && dry[0].Tracks[0].Name == "anim_body" && dry[0].Tracks[0].Frames.Count == 2, "XNB dry-run parse/metadata");
					ModReanimDefinition[] loaded = ModReanimRegistry.LoadReanimXnbFiles();
					Expect(loaded.Length == 1 && loaded[0].IsActive && ModReanimRegistry.GetReanimById("sample") == loaded[0] && loaded[0].Tracks[0].Frames[0].X == 12f && loaded[0].Tracks[0].Frames[0].Y == -4f, "XNB registry load");
					ModReanimDefinition again = ModReanimRegistry.LoadReanimXnbFiles()[0];
					Expect(ReferenceEquals(again, loaded[0]), "XNB identical reload idempotent");
					bool conflict = false;
					File.WriteAllBytes(Path.Combine(folder, "sample.xnb"), MakeXnb());
					// Same bytes keep the live entry; alternate bytes under the same id must be rejected.
					byte[] changed = MakeXnb(); changed[changed.Length - 1] = 0; // still same timeline; alter text? CopyPrevious byte tag -> Placeholder tag 2
					changed[changed.Length - 1] = 2;
					File.WriteAllBytes(Path.Combine(folder, "sample.xnb"), changed);
					try { ModReanimRegistry.LoadReanimXnbFiles(); } catch (ArgumentException) { conflict = true; }
					Expect(conflict && ReferenceEquals(ModReanimRegistry.GetReanimById("sample"), loaded[0]), "XNB changed content conflict protected");
					bool badHeader = false;
					File.WriteAllBytes(Path.Combine(folder, "bad.xnb"), MakeXnb(true, true));
					try { ModReanimRegistry.LoadReanimXnbFiles(); } catch (ArgumentException) { badHeader = true; }
					Expect(badHeader, "XNB malformed/compressed rejected");
					byte[] stress = MakeStressXnb();
					ReanimatorTrack[] stressTracks;
					ReanimatorDefinition stressEngine; System.Collections.Generic.List<ModReanimTrackDef> stressSource;
					ModReanimXnb.ParseNative(stress, out stressEngine, out stressSource);
					stressTracks = stressEngine.mTracks;
					Expect(stressEngine.mTrackCount == 109 && stressTracks.Length == 109 && stressTracks[0].mTransformCount == 4100 && stressTracks[0].mName == "track_0" && stressTracks[108].mName == "track_0",
						"XNB accepts 109 tracks, duplicate names and 4100 frames/track (no artificial 60s cap)");
					File.WriteAllBytes(Path.Combine(folder, "stress.xnb"), stress);
					ModReanimDefinition stressDef = ModReanimRegistry.RegisterReanimFromXnbFile("stress.xnb", "stress");
					Expect(stressDef != null && stressDef.IsActive && stressDef.Tracks.Count == 109 && stressDef.Tracks[0].Frames.Count == 4100 && stressDef.Tracks[108].Name == "track_0" && ModReanimRegistry.GetReanimById("stress") == stressDef,
						"XNB stress definition registers through parallel channel");
					Expect(ModReanimRegistry.UnregisterReanim("sample") && ModReanimRegistry.GetReanimById("sample") == null, "XNB unregister");
					Expect(ModReanimRegistry.UnregisterReanim("stress") && ModReanimRegistry.GetReanimById("stress") == null, "XNB stress unregister");
					ModReanimRegistry.RemoveReanimsByOwner(Owner);
				}
			}
			catch (Exception ex) { failed++; fail = ex.GetType().Name + ": " + ex.Message; }
			finally
			{
				try { ModReanimRegistry.RemoveReanimsByOwner(Owner); } catch { }
				try { if (Directory.Exists(ownerRoot)) Directory.Delete(ownerRoot, true); } catch { }
			}
			theReport.AppendLine("原生 XNB 重动画并行加载自检: " + (failed == 0 ? "通过" : "失败！") + " (" + passed + " passed, " + failed + " failed)" + (fail != null ? " [" + fail + "]" : "（XNB 解析/元数据 / dry-run / 注册 / 幂等重载 / 变更冲突 / 坏头拒绝 / 109轨·重复名·4100帧超60秒扩容回归 / 注销清理）"));
			return failed == 0;
		}
	}
}
