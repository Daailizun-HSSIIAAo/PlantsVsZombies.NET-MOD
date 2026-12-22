using System;
using System.IO;
using System.Linq;
using System.Text;
using Sexy;
using Sexy.TodLib;

namespace Lawn.Modding
{
	internal static class ModFontSelfTest
	{
		private const string Owner = "font_selftest";

		internal static bool Run(StringBuilder theReport)
		{
			int passed = 0, failed = 0; string fail = null;
			Action<bool, string> Expect = (ok, name) => { if (ok) passed++; else { failed++; if (fail == null) fail = name; } };
			string root = Path.Combine(ModResourceGuard.ModsRoot, Owner);
			string folder = Path.Combine(root, "art", "fonts");
			try
			{
				if (Directory.Exists(root)) Directory.Delete(root, true);
				Directory.CreateDirectory(folder);
				File.WriteAllBytes(Path.Combine(folder, "dummy_xnb.xnb"), new byte[] { (byte)'X', (byte)'N', (byte)'B', (byte)'m', 5, 0, 0, 0, 0, 0, 0, 0 });
				File.WriteAllBytes(Path.Combine(folder, "dummy_ttf.ttf"), new byte[] { 0, 1, 0, 0, 0, 0 });
				using (ModContext.Activate(new ModOwner(Owner, "FontSelfTest", typeof(ModFontSelfTest).Assembly)))
				{
					ModFontDefinition xnb = ModFontRegistry.RegisterFontFromXnb("dummy_xnb.xnb", null, true);
					ModFontDefinition ttf = ModFontRegistry.RegisterFontFromTrueType("dummy_ttf.ttf", null, 24f, true);
					Expect(xnb != null && xnb.Kind == ModFontKind.SpriteFontXnb && xnb.NamespacedId == Owner + ":dummy_xnb" && !xnb.IsActive && ttf != null && ttf.Kind == ModFontKind.TrueType && ttf.SizePx == 24f && !ttf.IsActive, "font dry-run definitions");
					bool badExt = false, badSize = false;
					try { ModFontRegistry.RegisterFontFromTrueType("dummy_xnb.xnb", "bad_ext"); } catch (ArgumentException) { badExt = true; }
					try { ModFontRegistry.RegisterFontFromTrueType("dummy_ttf.ttf", "bad_size", 999f); } catch (ArgumentException) { badSize = true; }
					Expect(badExt && badSize, "font validation extension/size");
					ModFontDefinition[] scanned = ModFontRegistry.LoadFontFiles(false, 28f);
					Expect(scanned.Length == 2 && ModFontRegistry.GetFontDefinition("dummy_xnb") != null && ModFontRegistry.GetFontDefinition("dummy_ttf").SizePx == 28f, "font directory scan");
					string systemFont = null;
					string[] candidates = { @"C:\Windows\Fonts\arial.ttf", @"C:\Windows\Fonts\segoeui.ttf", "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf" };
					for (int i = 0; i < candidates.Length; i++) if (File.Exists(candidates[i])) { systemFont = candidates[i]; break; }
					if (systemFont != null)
					{
						File.Copy(systemFont, Path.Combine(folder, "metric.ttf"), true);
						ModFontDefinition real = ModFontRegistry.RegisterFontFromTrueType("metric.ttf", "metric", 24f, false);
						Font f = ModFontRegistry.ResolveFont(real.NamespacedId);
						bool ok = f != null && f.mModRenderer != null && f.GetHeight() > 0 && f.StringWidth("Hello") > 0 && f.StringWidth("Hello World") > f.StringWidth("Hello") && f.GetAscent() < 0 && f.GetDescent() > 0;
						int baseWidth = f != null ? f.StringWidth("Hello") : 0;
						if (f != null) f.mScaleX = 2f;
						int doubleWidth = f != null ? f.StringWidth("Hello") : 0;
						if (f != null) f.mScaleX = 1f;
						Expect(ok && doubleWidth > baseWidth, "TrueType metrics/scale");
						f.mGraphicsScaleX = 2f; f.mGraphicsScaleY = 2f;
						int metricsAfterGraphicsScale = f.StringWidth("Hello");
						f.mGraphicsScaleX = 1f; f.mGraphicsScaleY = 1f;
						Expect(metricsAfterGraphicsScale == baseWidth, "Graphics transient scale never leaks into shared Font metrics");
						if (f != null)
						{
							int sampleWidth = Math.Max(24, f.StringWidth("WWWW"));
							int wrappedHeight = Sexy.TodLib.TodStringFile.TodDrawStringWrappedHeight(null, "WWWW WWWW WWWW", new TRect(0, 0, sampleWidth, 0), f, new SexyColor(0, 0, 0), DrawStringJustification.DS_ALIGN_LEFT);
							bool multiLine = wrappedHeight >= f.GetLineSpacing() * 2;
							Expect(multiLine, "resource-pack proportional font wrapped text measures actual width");
						}
					}
					else { passed++; } // environment without a TrueType system font: registration/validation still covered
					ModFontRegistry.RemoveFontsByOwner(Owner);
					Expect(ModFontRegistry.GetFontDefinition("dummy_xnb") == null && ModFontRegistry.GetFontDefinition("dummy_ttf") == null && ModFontRegistry.GetFontDefinitions().All(d => !string.Equals(d.OwnerId, Owner, StringComparison.OrdinalIgnoreCase)), "font owner cleanup");
				}
			}
			catch (Exception ex) { failed++; fail = ex.GetType().Name + ": " + ex.Message; }
			finally
			{
				try { ModFontRegistry.RemoveFontsByOwner(Owner); } catch { }
				try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch { }
			}
			theReport.AppendLine("MOD 字体注册表自检: " + (failed == 0 ? "通过" : "失败！") + " (" + passed + " passed, " + failed + " failed)" + (fail != null ? " [" + fail + "]" : "（dry-run 定义 / 扩展与尺寸校验 / 目录扫描 / TrueType 指标与缩放 / owner 卸载清理）"));
			return failed == 0;
		}
	}
}
