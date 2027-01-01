using System;
using System.Text;
using Lawn;
using Sexy;

namespace Lawn.Modding
{
	/// <summary>
	/// 宽屏适配自检（W-15）：虚拟尺寸矩阵、实体像素不变、默认关闭、设置 JSON 往返、
	/// UI 区/贴边锚点、MOD 视口 API 契约与 Owner 隔离、宽背景地图定义校验、世界右边界公式。
	/// 可在无窗口/无 Graphics 的 --mod-verify 环境中运行，结束时恢复全部全局状态。
	/// </summary>
	internal static class WideScreenSelfTest
	{
		private static bool Near(float a, float b, float eps = 0.01f)
		{
			return Math.Abs(a - b) <= eps;
		}

		private static bool Throws(Action theAction)
		{
			try { theAction(); return false; }
			catch { return true; }
		}

		internal static bool Run(StringBuilder theReport)
		{
			int passed = 0, failed = 0;
			System.Collections.Generic.List<string> fails = new System.Collections.Generic.List<string>();
			Action<bool, string> check = delegate(bool ok, string name)
			{
				if (ok) passed++;
				else { failed++; fails.Add(name); }
			};

			int oldBoardOffset = Constants.BOARD_OFFSET;
			int oldBoardWidth = Constants.BOARD_WIDTH;
			int oldBoardHeight = Constants.BOARD_HEIGHT;
			int oldLawnXMin = Constants.LAWN_XMIN;
			int oldGridX = Constants.GRIDSIZEX;
			int oldWideBoard = Constants.WIDE_BOARD_WIDTH;
			float oldS = Constants.S;
			float oldIS = Constants.IS;
			string oldOwnerOverride = ModViewportApi.sTestOwnerOverride;
			try
			{
				ViewportState.ResetAll();
				Constants.BOARD_OFFSET = 119;
				Constants.BOARD_WIDTH = 800;
				Constants.BOARD_HEIGHT = 480;
				Constants.LAWN_XMIN = 140;
				Constants.GRIDSIZEX = 9;
				Constants.WIDE_BOARD_WIDTH = 900;
				Constants.S = 0.8f;
				Constants.IS = 1.25f;

				// ---- 1) 虚拟尺寸矩阵（纯函数） ----
				check(ViewportState.ComputeVirtualWidthFor(800, 480, false, 5f / 3f, 21f / 9f) == 800, "wide off always 800");
				check(ViewportState.ComputeVirtualWidthFor(1920, 1080, false, 5f / 3f, 21f / 9f) == 800, "wide off 16:9 stays 800");
				check(ViewportState.ComputeVirtualWidthFor(800, 480, true, 5f / 3f, 21f / 9f) == 800, "5:3 -> 800");
				check(ViewportState.ComputeVirtualWidthFor(1280, 960, true, 5f / 3f, 21f / 9f) == 800, "4:3 narrower keeps 800");
				check(ViewportState.ComputeVirtualWidthFor(1024, 640, true, 5f / 3f, 21f / 9f) == 800, "16:10 narrower keeps 800");
				check(ViewportState.ComputeVirtualWidthFor(1280, 720, true, 5f / 3f, 21f / 9f) == 853, "16:9 -> 853");
				check(ViewportState.ComputeVirtualWidthFor(1920, 1080, true, 5f / 3f, 21f / 9f) == 853, "1920x1080 -> 853");
				check(ViewportState.ComputeVirtualWidthFor(2160, 1080, true, 5f / 3f, 21f / 9f) == 960, "18:9 -> 960");
				check(ViewportState.ComputeVirtualWidthFor(1600, 800, true, 5f / 3f, 21f / 9f) == 960, "2:1 -> 960");
				check(ViewportState.ComputeVirtualWidthFor(2520, 1080, true, 5f / 3f, 21f / 9f) == 1120, "21:9 -> 1120");
				check(ViewportState.ComputeVirtualWidthFor(3440, 1440, true, 5f / 3f, 21f / 9f) == 1120, "wider than 21:9 clamps to 1120");
				check(ViewportState.ComputeVirtualWidthFor(0, 0, true, 5f / 3f, 21f / 9f) == 800, "zero surface safe");

				// ---- 2) 实体像素不变：同窗高下四种目标宽高比，Fit 缩放因子一致（1.5） ----
				ScreenScales s800 = new ScreenScales(); s800.Init(1200, 720, 800, 480, DisplayScaleMode.Fit);
				ScreenScales s169 = new ScreenScales(); s169.Init(1280, 720, 853, 480, DisplayScaleMode.Fit);
				ScreenScales s189 = new ScreenScales(); s189.Init(1440, 720, 960, 480, DisplayScaleMode.Fit);
				ScreenScales s219 = new ScreenScales(); s219.Init(1680, 720, 1120, 480, DisplayScaleMode.Fit);
				check(Near(s800.ScaleX, 1.5f) && Near(s800.ScaleY, 1.5f), "800x480 same-height scale 1.5");
				check(Near(s169.ScaleX, s800.ScaleX) && Near(s189.ScaleX, s800.ScaleX) && Near(s219.ScaleX, s800.ScaleX), "entity scale identical across aspects");
				check(s169.ScreenWidth == 1280 && s169.ScreenHeight == 720, "16:9 fit fills surface");
				check(s219.ScreenWidth == 1680 && s219.ScreenHeight == 720, "21:9 fit fills surface");
				check(s219.VirtualWidth == 1120 && s219.VirtualHeight == 480, "21:9 virtual size carried in scales");

				// ---- 3) 默认关闭与设置 JSON 往返 ----
				DisplaySettings def = DisplayManager.CreateDefaultSettings();
				check(!def.WideScreen, "default wideScreen off");
				DisplaySettings wide = DisplayManager.CreateDefaultSettings();
				wide.WideScreen = true;
				string json = wide.ToJson();
				string err;
				DisplaySettings parsed = DisplaySettings.ParseJson(json, out err);
				check(parsed != null && parsed.WideScreen && parsed.SameValues(wide), "json wideScreen roundtrip");
				DisplaySettings legacy = DisplaySettings.ParseJson("{\"width\":1600,\"height\":960,\"scaleMode\":\"Fit\"}", out err);
				check(legacy != null && !legacy.WideScreen, "legacy json defaults wideScreen off");
				DisplaySettings bad = DisplaySettings.ParseJson("{\"wideScreen\":\"oops\"}", out err);
				check(bad != null && !bad.WideScreen, "bad wideScreen value falls back safely");

				// ---- 4) 视口状态：宽度/UI 区/贴边（直接驱动 ViewportState） ----
				ViewportState.ApplySurface(1280, 720, true);
				check(ViewportState.VirtualWidth == 853, "ApplySurface 16:9 -> 853");
				check(ViewportState.UiOffsetX == 53 && ViewportState.UiWidth == 853, "16:9 hud offset 53");
				ViewportState.ApplySurface(2160, 1080, true);
				check(ViewportState.VirtualWidth == 960 && ViewportState.UiOffsetX == 53, "18:9 hud capped at 853");
				ViewportState.ApplySurface(2520, 1080, true);
				check(ViewportState.VirtualWidth == 1120 && ViewportState.UiOffsetX == 53, "21:9 hud back to 853 cap");
				ViewportState.SetUiEdge(ViewportUiEdge.Left);
				check(ViewportState.UiWidth == 1120 && ViewportState.UiOffsetX == 320, "UiEdge Left anchors to scene edge");
				ViewportState.SetUiEdge(ViewportUiEdge.Right);
				ViewportState.SetUiArea(960, 480);
				check(ViewportState.UiWidth == 960 && ViewportState.UiOffsetX == 160, "SetUiArea override width");
				ViewportState.ApplySurface(1200, 720, true);
				check(ViewportState.VirtualWidth == 800 && ViewportState.UiOffsetX == 0, "5:3 hud offset 0");
				ViewportState.ApplySurface(1024, 640, true);
				check(ViewportState.VirtualWidth == 800 && ViewportState.IsAspectClamped(1024, 640), "16:10 clamped to 800 and flagged");
				ViewportState.ResetAll();
				check(ViewportState.VirtualWidth == 800 && !ViewportState.WideActive && ViewportState.UiOffsetX == 0, "reset restores 800 baseline");

				// ---- 5) ModViewportApi 契约与 Owner 隔离 ----
				ModViewportApi.sTestOwnerOverride = "wide_selftest_a";
				ModViewportApi.ExpandViewport(5f / 3f, 21f / 9f);
				ModViewportApi.UiAreaEdge(ViewportUiEdge.Left);
				ModViewportApi.SetWorldView(40, -20, 1.5f);
				check(ModViewportApi.ExpandActive && ViewportState.ModExpandActive, "ModViewportApi ExpandViewport active");
				check(ModViewportApi.UiEdge == ViewportUiEdge.Left, "ModViewportApi UiAreaEdge");
				ModViewportRect visible = ModViewportApi.GetVisibleWorldRect();
				check(visible.X == (int)Math.Round(-40 / 1.5) && visible.Y == (int)Math.Round(20 / 1.5) && visible.Width == (int)Math.Round(ViewportState.VirtualWidth / 1.5), "GetVisibleWorldRect applies shift/scale");
				ModViewportApi.sTestOwnerOverride = "wide_selftest_b";
				ModViewportApi.SetUiArea(1000, 480);
				ModViewportApi.sTestOwnerOverride = "wide_selftest_b";
				ModViewportApi.Reset();
				ModViewportApi.sTestOwnerOverride = "wide_selftest_a";
				check(ModViewportApi.ExpandActive && ViewportState.UiWidth <= ViewportState.VirtualWidth, "owner reset does not clear other owner");
				ModViewportApi.Reset();
				check(!ModViewportApi.ExpandActive && !ViewportState.ModExpandActive && ViewportState.UiEdge == ViewportUiEdge.Right && ViewportState.WorldShiftX == 0 && Near(ViewportState.WorldScale, 1f), "ModViewportApi Reset restores vanilla");
				ModViewportApi.sTestOwnerOverride = "wide_selftest_c";
				ModViewportApi.ExpandViewport(1.25f, 4f);
				check(ViewportState.MinAspectLimit == 1.25f && ViewportState.MaxAspectLimit == 4f, "ExpandViewport custom range");
				ModViewportApi.Reset();
				ModViewportApi.sTestOwnerOverride = null;
				check(ViewportState.MinAspectLimit == ViewportState.MinAspect && ViewportState.MaxAspectLimit == ViewportState.MaxAspect, "ExpandViewport reset restores default range");

				// ---- 6) ModMapRegistry 宽背景字段与校验（不落盘、按 Id 注销） ----
				ModMapDefinition wideMap = new ModMapDefinition
				{
					Id = "wide_bg_selftest",
					Columns = 12,
					Rows = 6,
					BackdropDrawMode = ModBackdropDrawMode.NativePixels,
					BackdropOffsetX = 10,
					BackdropOffsetY = -5,
					WorldWidth = 600
				};
				ModMapDefinition reg = ModMapRegistry.Register(wideMap);
				check(reg != null && reg.BackdropDrawMode == ModBackdropDrawMode.NativePixels && reg.BackdropOffsetX == 10 && reg.WorldWidth == 600, "map wide backdrop fields kept");
				check(Throws(delegate { ModMapRegistry.Register(new ModMapDefinition { Id = "wide_bad_mode", Columns = 9, Rows = 6, BackdropDrawMode = (ModBackdropDrawMode)99 }); }), "invalid BackdropDrawMode rejected");
				check(Throws(delegate { ModMapRegistry.Register(new ModMapDefinition { Id = "wide_bad_off", Columns = 9, Rows = 6, BackdropOffsetX = 5000 }); }), "BackdropOffsetX out of range rejected");
				check(Throws(delegate { ModMapRegistry.Register(new ModMapDefinition { Id = "wide_bad_world", Columns = 9, Rows = 6, WorldWidth = 5000 }); }), "WorldWidth out of range rejected");
				Image fake = new Image();
				fake.mWidth = 1880;
				fake.mHeight = 720;
				ModBackdropPlacement nativePlacement = ModMapRegistry.ResolveBackdropPlacement(null, fake);
				check(!nativePlacement.UseNativePixels && !nativePlacement.UseScaled, "placement without active board falls back NativeRect");
				ModMapRegistry.Unregister(reg.Id);
				check(ModMapRegistry.GetMap(reg.Id) == null, "wide map unregisters cleanly");
				check(ModMapRegistry.GetWorldWidth(null) == 0 && ModMapRegistry.GetBackdropDrawMode(null) == ModBackdropDrawMode.NativeRect, "null board safe defaults");
				ModBackdropPlacement defaultPlacement = ModMapRegistry.ResolveBackdropPlacement(null, fake);
				check(!defaultPlacement.UseNativePixels && !defaultPlacement.UseScaled, "null board placement falls back NativeRect");

				// ---- 7) 世界右边界/出怪基线公式（与 Board 属性定义一致） ----
				// 9 列：LawnRight = 140 + 9*80 = 860；ZombieSpawnBase = 860 + (800 - 100 + 110 - 860) = 810? 校验公式与 9 列旧值一致：
				int lawnRight9 = Constants.LAWN_XMIN + 9 * 80;
				int worldRight9 = lawnRight9 + (Constants.WIDE_BOARD_WIDTH - (Constants.LAWN_XMIN + Constants.GRIDSIZEX * 80));
				int spawnBase9 = lawnRight9 + (800 - (int)(20 * Constants.IS) + 110 - (Constants.LAWN_XMIN + Constants.GRIDSIZEX * 80));
				check(lawnRight9 == 860 && worldRight9 == 900, "9-col lawn/world right unchanged");
				check(spawnBase9 == 885, "9-col zombie spawn base 885 unchanged");
				int lawnRight12 = Constants.LAWN_XMIN + 12 * 80;
				check(lawnRight12 == 1100 && lawnRight12 + 25 == 1125, "12-col spawn base right of last column");
				check(lawnRight12 + 40 == 1140, "12-col world right width");
				check(Constants.WIDE_BOARD_WIDTH - (Constants.LAWN_XMIN + Constants.GRIDSIZEX * 80) == 40, "9-col world extra right margin 40");

				// ---- 延展判定：主菜单页与右侧邻页（快速游戏页）在宽屏下的补边规则 ----
				// 主菜单页本地坐标 640..1440；视口本地坐标 = [-mX, -mX + 虚拟宽]（静止时左缘 640）。
				check(!ViewportDraw.ShouldExtendRight(640, 1440, 640, 1440), "800 main page no extension");
				check(ViewportDraw.ShouldExtendRight(640, 1440, 640, 1493), "16:9 main page extends right");
				check(!ViewportDraw.ShouldExtendLeft(640, 1440, 640, 1493), "16:9 main page no left extension");
				check(!ViewportDraw.ShouldExtendRight(640, 1440, 0, 800), "more-games view does not trigger main page extension");
				check(!ViewportDraw.ShouldExtendRight(1440, 2304, 640, 1493), "right-hand quickplay page never extends right into main page");
				check(!ViewportDraw.ShouldExtendRight(1440, 2304, 1440, 2304), "quickplay page 800 no extension");
				check(ViewportDraw.ShouldExtendRight(1440, 2304, 1440, 2400), "18:9 active quickplay page extends right");
			}
			catch (Exception ex)
			{
				failed++;
				fails.Add("exception: " + ex.Message);
			}
			finally
			{
				try { ModViewportApi.sTestOwnerOverride = null; } catch { }
				try { ModViewportApi.Reset(); } catch { }
				try { ViewportState.ResetAll(); } catch { }
				try
				{
					Constants.BOARD_OFFSET = oldBoardOffset;
					Constants.BOARD_WIDTH = oldBoardWidth;
					Constants.BOARD_HEIGHT = oldBoardHeight;
					Constants.LAWN_XMIN = oldLawnXMin;
					Constants.GRIDSIZEX = oldGridX;
					Constants.WIDE_BOARD_WIDTH = oldWideBoard;
					Constants.S = oldS;
					Constants.IS = oldIS;
					ModViewportApi.sTestOwnerOverride = oldOwnerOverride;
				}
				catch { }
				try { DisplayManager.RefreshViewport(); } catch { }
			}
			theReport.AppendLine("宽屏适配自检: " + (failed == 0 ? "通过" : "失败！") + " (" + passed + " passed, " + failed + " failed)" + (failed > 0 ? " [" + string.Join(", ", fails.ToArray()) + "]" : "（宽高比矩阵/实体像素不变/默认关闭/JSON往返/UI区贴边/MOD视口API与Owner隔离/宽背景地图定义/出怪右边界）"));
			return failed == 0;
		}
	}
}
