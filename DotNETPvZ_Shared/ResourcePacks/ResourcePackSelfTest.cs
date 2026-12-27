using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using Lawn;
using Lawn.Modding;
using Sexy;
using Sexy.TodLib;

namespace Lawn.ResourcePacks
{
	internal static class ResourcePackSelfTest
	{
		private const string Owner = "resourcepack_selftest";
		private static void Write(string root, string rel, string text) { string full = Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar)); Directory.CreateDirectory(Path.GetDirectoryName(full)); File.WriteAllText(full, text, new UTF8Encoding(false)); }
		private static void WriteBytes(string root, string rel, byte[] bytes) { string full = Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar)); Directory.CreateDirectory(Path.GetDirectoryName(full)); File.WriteAllBytes(full, bytes); }

		internal static bool Run(StringBuilder theReport)
		{
			int passed = 0, failed = 0; string fail = null;
			Action<bool, string> Expect = (ok, name) => { if (ok) passed++; else { failed++; fail = (fail == null ? string.Empty : fail + ", ") + name; } };
			string root = Path.Combine(Path.GetTempPath(), "pvz_resourcepack_selftest_" + System.Diagnostics.Process.GetCurrentProcess().Id);
			string modOwnerRoot = Path.Combine(ModLoader.ModsDirectory ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Mods"), Owner);
			string cachedRoot = ResourcePackManager.ResourcePacksRoot;
			int oldTapId = Resources.SOUND_TAP;
			Image oldSeedPackets = AtlasResources.IMAGE_SEEDPACKETS;
			try
			{
				// 无头自检未启动原版 ResourceManager 时这些静态采样 ID 仍为 0；给被测槽位一个独立值以验证真实 ID→字段名映射。
				Resources.SOUND_TAP = 590119;
				if (Directory.Exists(root)) Directory.Delete(root, true);
				Directory.CreateDirectory(root);
				Write(root, "pack_a/pack.json", "{\"id\":\"pack_a\",\"name\":\"Low A\",\"version\":\"1.0\",\"enabledByDefault\":true}");
				Write(root, "pack_a/assets/pvz/text/msg.txt", "LOW_A");
				Write(root, "pack_a/assets/pvz/image/IMAGE_TEST.png", "A");
				Write(root, "pack_a/assets/pvz/sound/SOUND_TAP.wav", "RIFF");
				Write(root, "pack_b/pack.json", "{\"id\":\"pack_b\",\"name\":\"High B\",\"version\":\"2.0\",\"enabledByDefault\":true,\"fontSize\":40}");
				Write(root, "pack_b/assets/pvz/text/msg.txt", "HIGH_B");
				Write(root, "pack_b/assets/pvz/sound/SOUND_TAP.wav", "RIFF");
				Write(root, "pack_b/assets/pvz/sound/FOLEY_TESTLOOP.wav", "RIFF");
				Write(root, "pack_b/assets/pvz/reanim/REANIM_CATTAIL.json", "{\"id\":\"pack_cat\",\"fps\":14,\"tracks\":[{\"name\":\"pack_anim\",\"frames\":[{}]}]}");
				Write(root, "pack_b/assets/resourcepack_selftest/reanim/demo.json", "{\"id\":\"demo\",\"fps\":10,\"tracks\":[{\"name\":\"pack_body\",\"frames\":[{}]}]}");
				WriteBytes(root, "pack_b/assets/pvz/reanim/REANIM_LEGACY_RAW.reanim", ModLegacyReanimSelfTest.BuildRawXmlBytes());
				WriteBytes(root, "pack_b/assets/pvz/reanim/LEGACY_COMPILED.reanim.compiled", ModLegacyReanimSelfTest.BuildPcCompiled());
				// MOD 根目录内置 assets/：模拟一个已加载 MOD 对原版文本/重动画的覆盖（应与 MOD 同生命周期并低于外部资源包优先级）。
				string testModDir = Path.Combine(root, "test_mods", "asset_mod");
				Write(testModDir, "assets/pvz/text/mod_only.txt", "MOD_ONLY");
				Write(testModDir, "assets/pvz/text/msg.txt", "MOD_ASSET_LOW");
				WriteBytes(testModDir, "assets/pvz/font/ProbeFont.xnb", new byte[] { 1 });
				WriteBytes(testModDir, "assets/pvz/image/IMAGE_SEEDPACKETS.png", new byte[] { 1 });
				Write(testModDir, "assets/pvz/reanim/REANIM_CATTAIL.json", "{\"id\":\"mod_cat\",\"fps\":17,\"tracks\":[{\"name\":\"mod_pack_anim\",\"frames\":[{}]}]}");
				string sysFont = null;
				foreach (string c in new[] { @"C:\Windows\Fonts\arial.ttf", @"C:\Windows\Fonts\segoeui.ttf", "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf" }) if (File.Exists(c)) { sysFont = c; break; }
				if (sysFont != null)
				{
					byte[] ttf = File.ReadAllBytes(sysFont);
					WriteBytes(root, "pack_b/assets/pvz/font/Yahei.ttf", ttf);
					WriteBytes(root, "pack_b/assets/resourcepack_selftest/font/base.ttf", ttf);
					Directory.CreateDirectory(Path.Combine(modOwnerRoot, "art", "fonts"));
					File.WriteAllBytes(Path.Combine(modOwnerRoot, "art", "fonts", "base.ttf"), ttf);
				}
				string zipPath = Path.Combine(root, "zip_pack.zip");
				using (FileStream fs = File.Create(zipPath))
				using (ZipArchive za = new ZipArchive(fs, ZipArchiveMode.Create))
				{
					Action<string, string> add = (name, txt) => { ZipArchiveEntry e = za.CreateEntry(name); using (StreamWriter w = new StreamWriter(e.Open(), new UTF8Encoding(false))) w.Write(txt); };
					add("pack.json", "{\"id\":\"zip_pack\",\"name\":\"Zip C\",\"version\":\"3.0\"}");
					add("assets/pvz/text/msg.txt", "ZIP_C");
					add("assets/../escape.txt", "BAD");
				}
				Write(root, "enabled.json", "{\"enabled\":[\"zip_pack\",\"pack_b\",\"pack_a\"]}");
				ResourcePackManager.ResetForSelfTest(root);
				Expect(ResourcePackManager.GetPacks().Length == 3 && ResourcePackManager.GetResolvedLogicalIds().Length >= 7, "discover dir/zip packs + assets");
				string winner, rel; byte[] bytes;
				Expect(ResourcePackManager.TryResolveFile("pvz:text/msg", out bytes, out winner, out rel) && Encoding.UTF8.GetString(bytes) == "ZIP_C" && winner == "zip_pack", "zip highest priority");
				Expect(ResourcePackManager.TryResolveFile("pvz:image/image_test", out bytes, out winner, out rel) && Encoding.UTF8.GetString(bytes) == "A" && winner == "pack_a", "logical id case-insensitive fallback to low pack");
				Expect(ResourcePackManager.TryResolveFile("pvz:sound/SOUND_TAP", out bytes, out winner, out rel) && winner == "pack_b" && !ResourcePackManager.TryResolveFile("pvz:text/escape", out bytes, out winner, out rel), "sound resolver / traversal ignored");
				string sampleLogical, samplePack;
				Expect(ResourcePackManager.TryResolveFoleySampleLogicalId((uint)Resources.SOUND_TAP, "pvz:sound/FOLEY_TESTLOOP", out sampleLogical, out samplePack)
					&& string.Equals(sampleLogical, "pvz:sound/SOUND_TAP", StringComparison.OrdinalIgnoreCase) && samplePack == "pack_b", "Foley selected variation resolves SOUND_* sample override by priority");
				Expect(ResourcePackManager.TryResolveFoleySampleLogicalId(uint.MaxValue, "pvz:sound/FOLEY_TESTLOOP", out sampleLogical, out samplePack)
					&& string.Equals(sampleLogical, "pvz:sound/FOLEY_TESTLOOP", StringComparison.OrdinalIgnoreCase) && samplePack == "pack_b", "Foley FOLEY_* alias fallback");
				ResourcePackConflict[] conflicts = ResourcePackManager.GetConflicts();
				bool foundText = false;
				for (int i = 0; i < conflicts.Length; i++) if (conflicts[i].LogicalId == "pvz:text/msg" && conflicts[i].WinnerPackId == "zip_pack" && conflicts[i].CandidatePackIds.Length == 3) foundText = true;
				Expect(foundText, "conflict viewer candidates order");
				Expect(ResourcePackManager.SetPackEnabled("zip_pack", false), "disable zip pack");
				Expect(ResourcePackManager.TryResolveFile("pvz:text/msg", out bytes, out winner, out rel) && Encoding.UTF8.GetString(bytes) == "HIGH_B" && winner == "pack_b", "hot disable -> next priority wins");
				Expect(ResourcePackManager.MovePack("pack_a", -1) && ResourcePackManager.TryResolveFile("pvz:text/msg", out bytes, out winner, out rel) && winner == "pack_a", "move low pack up -> wins");
				Expect(ResourcePackManager.TryResolveFoleySampleLogicalId((uint)Resources.SOUND_TAP, "pvz:sound/FOLEY_TESTLOOP", out sampleLogical, out samplePack) && samplePack == "pack_a", "Foley sample priority hot-follows reorder");
				Expect(File.ReadAllText(Path.Combine(root, "enabled.json")).Contains("pack_a"), "priority persisted");
				using (ModContext.Activate(new ModOwner(Owner, "ResourcePackSelfTest", typeof(ResourcePackSelfTest).Assembly)))
				{
					ModReanimRegistry.RegisterReanim(new ModReanimDefinition { Id = "demo", Fps = 12, Tracks = new List<ModReanimTrackDef> { new ModReanimTrackDef { Name = "base_body", Frames = new List<ModReanimFrame> { new ModReanimFrame { Duration = 0.1f } } } } });
					ReanimatorDefinition eng;
					bool reOk = ResourcePackManager.TryGetReanim(Owner + ":reanim/demo", out eng);
					Expect(reOk && eng != null && Math.Abs(eng.mFPS - 10f) < 0.01f && eng.mTracks[0].mName == "pack_body", "MOD reanim file override [ok=" + reOk + " eng=" + (eng != null) + (eng != null ? " fps=" + eng.mFPS + " track=" + eng.mTracks[0].mName : "") + "]");
					ReanimatorDefinition rawPackEngine, compiledPackEngine;
					Expect(ResourcePackManager.TryGetReanim("pvz:reanim/REANIM_LEGACY_RAW", out rawPackEngine) && rawPackEngine != null && Math.Abs(rawPackEngine.mFPS - 15f) < 0.01f && rawPackEngine.mTrackCount == 2 && rawPackEngine.mTracks[0].mName == "anim_body", "resource pack raw .reanim logical mapping");
					Expect(ResourcePackManager.TryGetReanim("pvz:reanim/LEGACY_COMPILED", out compiledPackEngine) && compiledPackEngine != null && Math.Abs(compiledPackEngine.mFPS - 12f) < 0.01f && compiledPackEngine.mTracks[0].mTransforms[1].mFrame == -1f && compiledPackEngine.mTracks[0].mTransforms[1].mTransY == 20f, "resource pack .reanim.compiled compound suffix logical mapping");
					if (sysFont != null)
					{
						ModFontDefinition baseFont = ModFontRegistry.RegisterFontFromTrueType("base.ttf", "base", 16f);
						Font baseWrapper = ModFontRegistry.ResolveFont(Owner + ":base");
						int overW = baseWrapper != null ? baseWrapper.StringWidth("Hello") : 0;
						Font reference16 = ModFontRegistry.CreatePackFont("reference16", ModFontKind.TrueType, File.ReadAllBytes(sysFont), null, 16f);
						int refW = reference16 != null ? reference16.StringWidth("Hello") : 0;
						Expect(baseFont != null && baseWrapper != null && refW > 0 && overW > refW, "MOD font TTF file override + size map [ref=" + refW + " over=" + overW + "]");
						Font packFont; IModFontRenderer localized;
						Expect(ResourcePackManager.TryGetFont("pvz:font/Yahei", out packFont) && packFont != null && packFont.StringWidth("Hello") > 0 && ResourcePackManager.TryGetLocalizedFontRenderer((int)Loc_Font.kYahei, out localized) && localized != null, "builtin/localized font logical mapping");
						// 热禁用后旧控件仍持有的包装器必须保持可用（不能释放其渲染器）；重新启用时应复用同一包装器对象并热替换渲染器。
						bool disabledOk = ResourcePackManager.SetPackEnabled("pack_b", false);
						int widthWhileDisabled = packFont != null ? packFont.StringWidth("Hello") : 0;
						bool enabledAgainOk = ResourcePackManager.SetPackEnabled("pack_b", true);
						Font packFontAfter;
						bool reloaded = ResourcePackManager.TryGetFont("pvz:font/Yahei", out packFontAfter) && packFontAfter != null;
						Expect(disabledOk && widthWhileDisabled > 0 && enabledAgainOk && reloaded && object.ReferenceEquals(packFont, packFontAfter) && packFontAfter.StringWidth("Hello") > 0, "hot disable keeps stable font wrapper usable; re-enable swaps renderer on same wrapper");
					}
					ReanimatorDefinition vanilla = ResourcePackManager.ResolveVanillaReanim((int)ReanimationType.REANIM_CATTAIL);
					Expect(vanilla != null && Math.Abs(vanilla.mFPS - 14f) < 0.01f && vanilla.mTracks[0].mName == "pack_anim", "vanilla ReanimationType logical mapping [vanilla=" + (vanilla != null) + (vanilla != null ? " fps=" + vanilla.mFPS + " track=" + vanilla.mTracks[0].mName : "") + "]");
					// ---- MOD 内置 assets/ 资源覆盖 ----
					List<KeyValuePair<string, string>> modRoots = new List<KeyValuePair<string, string>>();
					modRoots.Add(new KeyValuePair<string, string>("asset_mod", testModDir));
					ResourcePackManager.SetModPackRootsForSelfTest(modRoots, root);
					ResourcePackInfo modPack = ResourcePackManager.GetPack("mod:asset_mod");
					Expect(modPack != null && modPack.IsModPack && modPack.ModId == "asset_mod" && modPack.Enabled && modPack.AssetCount >= 3, "MOD built-in assets discovered as read-only resource overlay");
					Expect(ResourcePackManager.TryResolveFile("pvz:text/mod_only", out bytes, out winner, out rel) && Encoding.UTF8.GetString(bytes) == "MOD_ONLY" && winner == "mod:asset_mod", "MOD built-in resource resolves by vanilla logical id");
					// pack_b 为已启用外部资源包：外部包仍高于 MOD 内置资源。
					Expect(ResourcePackManager.TryResolveFile("pvz:text/msg", out bytes, out winner, out rel) && winner == "pack_b" && Encoding.UTF8.GetString(bytes) == "HIGH_B", "external resource pack outranks MOD built-in assets");
					// 禁用全部外部包后，MOD 内置资源成为有效覆盖，并可直接替换原版重动画类型。
					ResourcePackManager.SetPackEnabled("pack_b", false);
					ResourcePackManager.SetPackEnabled("pack_a", false);
					Expect(ResourcePackManager.TryResolveFile("pvz:text/msg", out bytes, out winner, out rel) && winner == "mod:asset_mod" && Encoding.UTF8.GetString(bytes) == "MOD_ASSET_LOW", "MOD built-in assets override vanilla when no external pack provides the id");
					ReanimatorDefinition modVanilla = ResourcePackManager.ResolveVanillaReanim((int)ReanimationType.REANIM_CATTAIL);
					Expect(modVanilla != null && Math.Abs(modVanilla.mFPS - 17f) < 0.01f && modVanilla.mTracks[0].mName == "mod_pack_anim", "MOD built-in assets can override vanilla ReanimationType definition");
					Expect(!ResourcePackManager.SetPackEnabled("mod:asset_mod", false) && ResourcePackManager.MovePack("mod:asset_mod", -1) == false && modPack.Enabled, "MOD built-in resource overlay is read-only and follows MOD lifecycle");
					// An invalid payload exercises the cache path without requiring a graphics device.
					ResourcePackManager.TryGetFont("pvz:font/ProbeFont", out _);
					string fonts = Path.Combine(root, ".cache", "fonts");
					string[] cached = Directory.Exists(fonts) ? Directory.GetFiles(fonts, "*.xnb", SearchOption.AllDirectories) : Array.Empty<string>();
					Expect(cached.Length == 1 && !Path.GetRelativePath(fonts, cached[0]).Contains(':'), "MOD font cache accepts namespaced ids");
					var native = new Image { mWidth = 324, mHeight = 689, mNumRows = 13, mNumCols = 4 };
					AtlasResources.IMAGE_SEEDPACKETS = native;
					var images = (Dictionary<string, Image>)typeof(ResourcePackManager).GetField("sImages",
						System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static).GetValue(null);
					const string seedKey = "pvz:image/image_seedpackets";
					images[seedKey] = new Image { mWidth = 325, mHeight = 689 };
					ResourcePackManager.EnsureBuiltinOverridesApplied();
					Expect(AtlasResources.IMAGE_SEEDPACKETS == native, "reject partial atlas cells");
					var replacement = new Image { mWidth = 324, mHeight = 689 };
					replacement.GetCelWidth();
					replacement.GetCelHeight();
					images[seedKey] = replacement;
					ResourcePackManager.EnsureBuiltinOverridesApplied();
					var last = replacement.GetCelRect(51);
					Expect(AtlasResources.IMAGE_SEEDPACKETS == replacement && replacement.mNumRows == 13 && replacement.mNumCols == 4 &&
						replacement.GetCelWidth() == 81 && replacement.GetCelHeight() == 53 &&
						last.mX == 243 && last.mY == 636, "atlas override preserves 52 cells after cached 1x1 dimensions");
					ResourcePackManager.SetModPackRootsForSelfTest(null, root);
					Expect(AtlasResources.IMAGE_SEEDPACKETS == native, "unmount restores native atlas image");
					var pixels = new[] { new Microsoft.Xna.Framework.Color(100, 50, 0, 255), new Microsoft.Xna.Framework.Color(200, 100, 50, 128) };
					Expect(!ResourcePackManager.PremultiplyPixels(pixels.AsSpan(0, 1)) && ResourcePackManager.PremultiplyPixels(pixels) &&
						pixels[0].R == 100 && pixels[1].R == 100 && pixels[1].G == 50 && pixels[1].B == 25 && pixels[1].A == 128,
						"resource texture premultiplication skips opaque uploads and ignores rented tail");
					Expect(ResourcePackManager.GetPack("mod:asset_mod") == null && !ResourcePackManager.TryResolveFile("pvz:text/mod_only", out bytes, out winner, out rel) && !ResourcePackManager.TryGetReanim("pvz:reanim/REANIM_CATTAIL", out modVanilla), "removing MOD unloads its built-in assets and restores vanilla resolution");
				}
			}
			catch (Exception ex) { failed++; fail = ex.GetType().Name + ": " + ex.Message; }
			finally
			{
				try { Resources.SOUND_TAP = oldTapId; } catch { }
				try { ModFontRegistry.RemoveFontsByOwner(Owner); } catch { }
				try { ModReanimRegistry.RemoveReanimsByOwner(Owner); } catch { }
				try { if (Directory.Exists(modOwnerRoot)) Directory.Delete(modOwnerRoot, true); } catch { }
				try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch { }
				try { ResourcePackManager.ResetForSelfTest(cachedRoot); } catch { }
				AtlasResources.IMAGE_SEEDPACKETS = oldSeedPackets;
			}
			theReport.AppendLine("资源包系统自检: " + (failed == 0 ? "通过" : "失败！") + " (" + passed + " passed, " + failed + " failed)" + (fail != null ? " [" + fail + "]" : "（目录/ZIP 发现 / 逻辑 Id 解析 / 优先级与热切换 / 冲突链 / 持久化 / MOD重动画·字体覆盖 / 原版动画与字体映射）"));
			return failed == 0;
		}
	}
}
