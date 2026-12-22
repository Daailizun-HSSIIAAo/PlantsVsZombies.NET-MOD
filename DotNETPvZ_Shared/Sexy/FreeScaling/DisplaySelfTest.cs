// ============================================================================
// 显示设置 / 自由缩放自检（--mod-verify 调用，不依赖游戏窗口/图形设备）。
// 覆盖：ScreenScales 四种缩放策略的数学与矩阵、输入逆映射、裁剪坐标一致性、
//       DisplaySettings JSON 往返与容错归一化、分辨率筛选/排序/保留当前项、
//       DisplayManager 应用/回滚/事件异常隔离、ModDisplayApi 门面契约。
// 所有 DisplayManager.Apply 均使用 persist:false，不读写用户 display_settings.json。
// ============================================================================
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Microsoft.Xna.Framework;
using Lawn.Modding;

namespace Sexy
{
	internal static class DisplaySelfTest
	{
		private static bool Near(float theA, float theB)
		{
			return Math.Abs(theA - theB) <= 0.001f;
		}

		private static bool RectNear(TRect theA, TRect theB)
		{
			return theA.mX == theB.mX && theA.mY == theB.mY && theA.mWidth == theB.mWidth && theA.mHeight == theB.mHeight;
		}

		internal static bool Run(StringBuilder theReport)
		{
			int passed = 0;
			int failed = 0;
			List<string> failedNames = new List<string>();
			string error = null;
			int eventCounterA = 0;
			int eventCounterB = 0;
			DisplaySettings lastEventSettings = null;
			Action<DisplaySettings> throwingHandler = delegate(DisplaySettings s)
			{
				throw new InvalidOperationException("display self-test subscriber boom");
			};
			Action<DisplaySettings> countingHandlerA = delegate(DisplaySettings s)
			{
				eventCounterA++;
			};
			Action<DisplaySettings> countingHandlerB = delegate(DisplaySettings s)
			{
				eventCounterB++;
				lastEventSettings = s;
			};
			bool configExistedBefore = false;
			try
			{
				configExistedBefore = File.Exists(DisplayManager.ConfigPath);
			}
			catch
			{
			}

			Action<string, bool> check = delegate(string theName, bool theCondition)
			{
				if (theCondition)
				{
					passed++;
				}
				else
				{
					failed++;
					failedNames.Add(theName);
				}
			};

			try
			{
				// ---------- 1) ScreenScales：Fit / Stretch / Crop / Integer ----------
				ScreenScales scales = new ScreenScales();
				check("initial version zero", scales.Version == 0);
				scales.Init(1600, 960, 800, 480, DisplayScaleMode.Fit);
				check("fit 1600x960 scale", Near(scales.ScaleX, 2f) && Near(scales.ScaleY, 2f) && Near(scales.TranslationX, 0f) && Near(scales.TranslationY, 0f));
				check("fit 1600x960 sizes", scales.ScreenWidth == 1600 && scales.ScreenHeight == 960 && scales.VirtualWidth == 800 && scales.VirtualHeight == 480 && scales.ScaleMode == DisplayScaleMode.Fit);

				scales.Init(1280, 800, 800, 480, DisplayScaleMode.Fit);
				check("fit letterbox", Near(scales.ScaleX, 1.6f) && Near(scales.ScaleY, 1.6f) && Near(scales.TranslationX, 0f) && Near(scales.TranslationY, 16f));
				// Fit 原版整数取整：1024x768 -> 高 614，上下各留 77
				scales.Init(1024, 768, 800, 480, DisplayScaleMode.Fit);
				check("fit 1024x768 floor rounding", Near(scales.ScaleX, 1.28f) && Near(scales.ScaleY, 1.28f) && Near(scales.TranslationX, 0f) && Near(scales.TranslationY, 77f));
				// 窄屏：宽 1000，左右各留 12
				scales.Init(1024, 600, 800, 480, DisplayScaleMode.Fit);
				check("fit pillarbox", Near(scales.ScaleX, 1.25f) && Near(scales.ScaleY, 1.25f) && Near(scales.TranslationX, 12f) && Near(scales.TranslationY, 0f));

				scales.Init(1280, 800, 800, 480, DisplayScaleMode.Stretch);
				check("stretch non-uniform scale", Near(scales.ScaleX, 1.6f) && Near(scales.ScaleY, 800f / 480f) && Near(scales.TranslationX, 0f) && Near(scales.TranslationY, 0f) && scales.ScaleMode == DisplayScaleMode.Stretch);

				scales.Init(1280, 800, 800, 480, DisplayScaleMode.Crop);
				check("crop 1280x800 uniform max scale", Near(scales.ScaleX, 800f / 480f) && Near(scales.ScaleY, 800f / 480f) && Near(scales.TranslationX, -80f / 3f) && Near(scales.TranslationY, 0f) && scales.ScaleMode == DisplayScaleMode.Crop);
				scales.Init(1024, 768, 800, 480, DisplayScaleMode.Crop);
				check("crop 1024x768 negative x centered", Near(scales.ScaleX, 1.6f) && Near(scales.ScaleY, 1.6f) && Near(scales.TranslationX, -128f) && Near(scales.TranslationY, 0f));

				scales.Init(1600, 960, 800, 480, DisplayScaleMode.Integer);
				check("integer exact 2x", Near(scales.ScaleX, 2f) && Near(scales.ScaleY, 2f) && Near(scales.TranslationX, 0f) && Near(scales.TranslationY, 0f) && scales.ScaleMode == DisplayScaleMode.Integer);
				scales.Init(2560, 1440, 800, 480, DisplayScaleMode.Integer);
				check("integer 3x centered", Near(scales.ScaleX, 3f) && Near(scales.ScaleY, 3f) && Near(scales.TranslationX, 80f) && Near(scales.TranslationY, 0f));
				scales.Init(1366, 768, 800, 480, DisplayScaleMode.Integer);
				check("integer floors to 1x", Near(scales.ScaleX, 1f) && Near(scales.ScaleY, 1f) && Near(scales.TranslationX, 283f) && Near(scales.TranslationY, 144f));
				scales.Init(640, 360, 800, 480, DisplayScaleMode.Integer);
				check("integer below 1x falls back to fit", scales.ScaleMode == DisplayScaleMode.Fit && Near(scales.ScaleX, 0.75f) && Near(scales.ScaleY, 0.75f) && Near(scales.TranslationX, 20f) && Near(scales.TranslationY, 0f));

				// ---------- 2) 输入逆映射、矩阵与矩形映射一致性 ----------
				scales.Init(1280, 800, 800, 480, DisplayScaleMode.Stretch);
				float sx1 = 123.5f;
				float sy1 = 234.25f;
				float devX = sx1 * scales.ScaleX + scales.TranslationX;
				float devY = sy1 * scales.ScaleY + scales.TranslationY;
				check("stretch inverse roundtrip", Near(scales.inverseMapTouchX(devX), sx1) && Near(scales.inverseMapTouchY(devY), sy1));
				Vector2 matrixMapped = Vector2.Transform(new Vector2(sx1, sy1), scales.ScaleMatrix * scales.TranslationMatrix);
				check("stretch matrix matches map", Near(matrixMapped.X, devX) && Near(matrixMapped.Y, devY));
				TRect scaledRect = new TRect(10, 20, 100, 50);
				scales.Scale(ref scaledRect);
				check("stretch rect scale", scaledRect.mX == 16 && scaledRect.mY == 33 && scaledRect.mWidth == 160 && scaledRect.mHeight == 83);

				scales.Init(1280, 800, 800, 480, DisplayScaleMode.Crop);
				Vector2 cropCenter = Vector2.Transform(new Vector2(400f, 240f), scales.ScaleMatrix * scales.TranslationMatrix);
				check("crop center maps to screen center", Near(cropCenter.X, 640f) && Near(cropCenter.Y, 400f));
				float cropDevX = 0f * scales.ScaleX + scales.TranslationX;
				check("crop inverse handles negative translation", Near(scales.inverseMapTouchX(cropDevX), 0f) && Near(scales.inverseMapTouchY(scales.TranslationY), 0f));

				scales.Init(1280, 800, 800, 480, DisplayScaleMode.Fit);
				check("fit inverse top edge", Near(scales.inverseMapTouchX(0f), 0f) && Near(scales.inverseMapTouchY(16f), 0f) && Near(scales.inverseMapTouchY(784f), 480f));

				scales.Init(2560, 1440, 800, 480, DisplayScaleMode.Integer);
				Vector2 intMapped = Vector2.Transform(new Vector2(800f, 480f), scales.ScaleMatrix * scales.TranslationMatrix);
				check("integer matrix maps logical corner", Near(intMapped.X, 2480f) && Near(intMapped.Y, 1440f));
				check("integer inverse corner", Near(scales.inverseMapTouchX(2480f), 800f) && Near(scales.inverseMapTouchY(1440f), 480f));

				// 旧接口兼容：4 参 Init 默认为 Fit；显式平移重载保持等比缩放并递增 Version
				int versionBefore = scales.Version;
				scales.Init(800, 480, 800, 480);
				check("legacy 4-arg init defaults fit", scales.ScaleMode == DisplayScaleMode.Fit && Near(scales.ScaleX, 1f) && Near(scales.TranslationX, 0f) && scales.Version == versionBefore + 1);
				int versionBeforeSameSizeMode = scales.Version;
				scales.Init(800, 480, 800, 480, DisplayScaleMode.Stretch);
				check("version increments on mode switch same size", scales.Version == versionBeforeSameSizeMode + 1);
				scales.Init(100, 100, 800, 480, 10, 20);
				check("legacy explicit translation overload", Near(scales.TranslationX, 10f) && Near(scales.TranslationY, 20f) && Near(scales.ScaleX, 0.125f) && Near(scales.ScaleY, 0.125f) && Near(scales.ScaleRatioMin, 0.125f) && Near(scales.inverseMapTouchX(10f), 0f) && Near(scales.inverseMapTouchY(20f), 0f));

				// 非法模式回退 Fit；零/负尺寸安全钳制
				scales.Init(1280, 800, 800, 480, (DisplayScaleMode)999);
				check("invalid mode falls back fit", scales.ScaleMode == DisplayScaleMode.Fit && Near(scales.ScaleX, 1.6f));
				scales.Init(0, -1, 0, -5, DisplayScaleMode.Stretch);
				check("zero sizes clamped safely", scales.ScreenWidth == 1 && scales.ScreenHeight == 1 && scales.VirtualWidth == 1 && scales.VirtualHeight == 1 && Near(scales.ScaleX, 1f) && Near(scales.ScaleY, 1f));

				// ---------- 3) DisplaySettings JSON / 校验 / 显示名 ----------
				DisplaySettings original = new DisplaySettings
				{
					Width = 1920,
					Height = 1080,
					FullScreen = true,
					Borderless = true,
					ScaleMode = DisplayScaleMode.Crop
				};
				DisplaySettings cloned = original.Clone();
				check("clone equal but distinct", cloned.SameValues(original) && !object.ReferenceEquals(cloned, original));
				cloned.Width = 800;
				check("clone independent", original.Width == 1920 && !cloned.SameValues(original));
				string json = original.ToJson();
				string parseError = "sentinel";
				DisplaySettings reparsed = DisplaySettings.ParseJson(json, out parseError);
				check("json roundtrip", reparsed != null && parseError == null && reparsed.SameValues(original));
				check("json field names", json.IndexOf("\"width\"", StringComparison.Ordinal) >= 0
					&& json.IndexOf("\"height\"", StringComparison.Ordinal) >= 0
					&& json.IndexOf("\"fullScreen\"", StringComparison.Ordinal) >= 0
					&& json.IndexOf("\"borderless\"", StringComparison.Ordinal) >= 0
					&& json.IndexOf("\"scaleMode\"", StringComparison.Ordinal) >= 0);

				parseError = null;
				DisplaySettings tolerant = DisplaySettings.ParseJson(
					"{\"Width\": 1024, \"HEIGHT\": 576, \"FullScreen\": \"true\", \"Borderless\": \"false\", \"ScaleMode\": \"fill\", \"unknownField\": 123}",
					out parseError);
				check("json case-insensitive + unknown field + string bool", tolerant != null && parseError == null
					&& tolerant.Width == 1024 && tolerant.Height == 576 && tolerant.FullScreen && !tolerant.Borderless && tolerant.ScaleMode == DisplayScaleMode.Crop);

				parseError = null;
				DisplaySettings defaultsOnly = DisplaySettings.ParseJson("{}", out parseError);
				check("json empty object uses defaults", defaultsOnly != null && parseError == null
					&& defaultsOnly.Width == 1600 && defaultsOnly.Height == 960 && !defaultsOnly.FullScreen && !defaultsOnly.Borderless && defaultsOnly.ScaleMode == DisplaySettings.DefaultScaleMode);

				parseError = null;
				DisplaySettings messy = DisplaySettings.ParseJson(
					"{\"width\": \"abc\", \"height\": true, \"fullScreen\": \"nope\", \"scaleMode\": \"???\"}",
					out parseError);
				check("json invalid field values tolerated", messy != null && parseError == null
					&& messy.Width == 1600 && messy.Height == 960 && !messy.FullScreen && messy.ScaleMode == DisplaySettings.DefaultScaleMode);

				parseError = null;
				DisplaySettings clampedLow = DisplaySettings.ParseJson("{\"width\":10,\"height\":10}", out parseError);
				check("json clamps low bounds", clampedLow != null && clampedLow.Width == DisplaySettings.MinWidth && clampedLow.Height == DisplaySettings.MinHeight);
				parseError = null;
				DisplaySettings clampedHigh = DisplaySettings.ParseJson("{\"width\":99999,\"height\":99999}", out parseError);
				check("json clamps high bounds", clampedHigh != null && clampedHigh.Width == DisplaySettings.MaxWidth && clampedHigh.Height == DisplaySettings.MaxHeight);

				parseError = null;
				DisplaySettings badJson = DisplaySettings.ParseJson("{ not valid json", out parseError);
				check("invalid json returns null with error", badJson == null && !string.IsNullOrEmpty(parseError));
				parseError = null;
				check("empty json rejected", DisplaySettings.ParseJson("   ", out parseError) == null && !string.IsNullOrEmpty(parseError));

				DisplaySettings normalizeCase = new DisplaySettings { Width = -5, Height = 0, ScaleMode = (DisplayScaleMode)42 };
				normalizeCase.Normalize();
				check("normalize negative/zero/invalid mode", normalizeCase.Width == 800 && normalizeCase.Height == 480 && normalizeCase.ScaleMode == DisplaySettings.DefaultScaleMode);

				DisplayScaleMode mode;
				check("parse mode fit", DisplaySettings.TryParseScaleMode("Fit", out mode) && mode == DisplayScaleMode.Fit);
				check("parse mode letterbox", DisplaySettings.TryParseScaleMode("letterbox", out mode) && mode == DisplayScaleMode.Fit);
				check("parse mode stretch", DisplaySettings.TryParseScaleMode("  STRETCH ", out mode) && mode == DisplayScaleMode.Stretch);
				check("parse mode crop", DisplaySettings.TryParseScaleMode("Crop", out mode) && mode == DisplayScaleMode.Crop);
				check("parse mode fill alias", DisplaySettings.TryParseScaleMode("Fill", out mode) && mode == DisplayScaleMode.Crop);
				check("parse mode integer", DisplaySettings.TryParseScaleMode("Integer", out mode) && mode == DisplayScaleMode.Integer);
				check("parse mode int alias", DisplaySettings.TryParseScaleMode("int", out mode) && mode == DisplayScaleMode.Integer);
				check("parse mode numeric 2", DisplaySettings.TryParseScaleMode("2", out mode) && mode == DisplayScaleMode.Crop);
				check("parse mode numeric 3", DisplaySettings.TryParseScaleMode("3", out mode) && mode == DisplayScaleMode.Integer);
				check("parse mode numeric out of range rejected", !DisplaySettings.TryParseScaleMode("4", out mode) && mode == DisplaySettings.DefaultScaleMode);
				check("parse mode unknown rejected", !DisplaySettings.TryParseScaleMode("zoom", out mode) && mode == DisplaySettings.DefaultScaleMode);
				check("parse mode empty rejected", !DisplaySettings.TryParseScaleMode(null, out mode) && !DisplaySettings.TryParseScaleMode(" ", out mode));

				HashSet<string> modeNames = new HashSet<string>();
				DisplayScaleMode[] allModes = DisplayManager.GetAvailableScaleModes();
				check("available scale modes four", allModes != null && allModes.Length == 4
					&& Array.IndexOf(allModes, DisplayScaleMode.Fit) >= 0
					&& Array.IndexOf(allModes, DisplayScaleMode.Stretch) >= 0
					&& Array.IndexOf(allModes, DisplayScaleMode.Crop) >= 0
					&& Array.IndexOf(allModes, DisplayScaleMode.Integer) >= 0);
				for (int i = 0; i < 4; i++)
				{
					string name = DisplaySettings.GetScaleModeDisplayName((DisplayScaleMode)i);
					if (!string.IsNullOrEmpty(name))
					{
						modeNames.Add(name);
					}
				}
				check("scale mode display names distinct", modeNames.Count == 4);

				// ---------- 4) 分辨率筛选/排序/去重/越界/保留当前项 ----------
				DisplayResolution current = new DisplayResolution(1600, 960);
				DisplayResolution[] filtered = DisplayManager.FilterAndSortResolutions(
					new DisplayResolution[]
					{
						new DisplayResolution(1920, 1080),
						new DisplayResolution(100, 100),
						new DisplayResolution(99999, 99999),
						new DisplayResolution(800, 480),
						new DisplayResolution(800, 480),
						new DisplayResolution(1024, 576),
						new DisplayResolution(0, 480)
					},
					current,
					DisplaySettings.MinWidth, DisplaySettings.MinHeight,
					DisplaySettings.MaxWidth, DisplaySettings.MaxHeight);
				check("filter/sort dedup bounds + keep current", filtered.Length == 4
					&& filtered[0].Equals(new DisplayResolution(800, 480))
					&& filtered[1].Equals(new DisplayResolution(1024, 576))
					&& filtered[2].Equals(new DisplayResolution(1600, 960))
					&& filtered[3].Equals(new DisplayResolution(1920, 1080)));

				DisplayResolution[] tieMain = DisplayManager.FilterAndSortResolutions(
					new DisplayResolution[]
					{
						new DisplayResolution(1280, 720),
						new DisplayResolution(1024, 900),
						new DisplayResolution(1280, 720)
					},
					new DisplayResolution(800, 480),
					DisplaySettings.MinWidth, DisplaySettings.MinHeight,
					DisplaySettings.MaxWidth, DisplaySettings.MaxHeight);
				check("filter/sort ties by width then height", tieMain.Length == 3
					&& tieMain[0].Equals(new DisplayResolution(800, 480))
					&& tieMain[1].Equals(new DisplayResolution(1024, 900))
					&& tieMain[2].Equals(new DisplayResolution(1280, 720)));

				DisplayResolution[] keepOutOfRangeCurrent = DisplayManager.FilterAndSortResolutions(
					null,
					new DisplayResolution(100, 100),
					DisplaySettings.MinWidth, DisplaySettings.MinHeight,
					DisplaySettings.MaxWidth, DisplaySettings.MaxHeight);
				check("null candidates keeps positive current", keepOutOfRangeCurrent.Length == 1 && keepOutOfRangeCurrent[0].Equals(new DisplayResolution(100, 100)));
				DisplayResolution[] zeroCurrent = DisplayManager.FilterAndSortResolutions(null, new DisplayResolution(0, 0), 320, 240, 7680, 4320);
				check("zero current not added", zeroCurrent.Length == 0);

				DisplayResolution[] available = DisplayManager.GetAvailableResolutions();
				DisplaySettings activeDefault = DisplayManager.CreateDefaultSettings();
				bool availableHasDefault = false;
				bool availableHas800 = false;
				bool availableSorted = available != null && available.Length > 0;
				for (int i = 0; i < (available != null ? available.Length : 0); i++)
				{
					if (available[i].Equals(new DisplayResolution(activeDefault.Width, activeDefault.Height))) availableHasDefault = true;
					if (available[i].Equals(new DisplayResolution(800, 480))) availableHas800 = true;
					if (i > 0)
					{
						long prevArea = (long)available[i - 1].Width * available[i - 1].Height;
						long curArea = (long)available[i].Width * available[i].Height;
						if (prevArea > curArea || (prevArea == curArea && available[i - 1].Width > available[i].Width))
						{
							availableSorted = false;
						}
					}
				}
				check("available resolutions nonempty sorted contains defaults", available != null && available.Length >= 10 && availableHasDefault && availableHas800 && availableSorted);

				// ---------- 5) DisplayManager 平台默认值/应用/事件隔离/恢复默认 ----------
				DisplaySettings defaults = DisplayManager.CreateDefaultSettings();
				check("defaults normalized", defaults.Width >= DisplaySettings.MinWidth && defaults.Width <= DisplaySettings.MaxWidth
					&& defaults.Height >= DisplaySettings.MinHeight && defaults.Height <= DisplaySettings.MaxHeight
					&& Enum.IsDefined(typeof(DisplayScaleMode), defaults.ScaleMode));
#if ANDROID
				check("android defaults fullscreen borderless off", defaults.FullScreen && !defaults.Borderless && !DisplayManager.SupportsWindowedMode);
#else
				check("pc defaults 1600x960 windowed stretch", defaults.Width == 1600 && defaults.Height == 960 && !defaults.FullScreen && !defaults.Borderless && defaults.ScaleMode == DisplaySettings.DefaultScaleMode && defaults.ScaleMode == DisplayScaleMode.Stretch && DisplayManager.SupportsWindowedMode);
#endif
				check("config path ends with file name", !string.IsNullOrEmpty(DisplayManager.ConfigPath)
					&& string.Equals(Path.GetFileName(DisplayManager.ConfigPath), DisplayManager.ConfigFileName, StringComparison.OrdinalIgnoreCase));

				DisplayManager.Changed += throwingHandler;
				DisplayManager.Changed += countingHandlerA;
				DisplayManager.Changed += countingHandlerB;
				try
				{
					eventCounterA = 0;
					eventCounterB = 0;
					lastEventSettings = null;
					DisplaySettings target = new DisplaySettings
					{
						Width = 1280,
						Height = 720,
						FullScreen = false,
						Borderless = true,
						ScaleMode = DisplayScaleMode.Stretch
					};
					bool applied = DisplayManager.Apply(target, false);
					DisplaySettings now = DisplayManager.Current;
#if ANDROID
					bool expectAppliedFs = true;
					bool expectAppliedBorderless = false;
#else
					bool expectAppliedFs = false;
					bool expectAppliedBorderless = true;
#endif
					check("apply persist false succeeds", applied);
					check("apply normalizes platform result", now.Width == 1280 && now.Height == 720
						&& now.FullScreen == expectAppliedFs && now.Borderless == expectAppliedBorderless
						&& now.ScaleMode == DisplayScaleMode.Stretch);
					check("apply does not mutate input", target.FullScreen == false && target.Borderless == true && target.Width == 1280);
					check("changed event isolates throwing subscriber", eventCounterA == 1 && eventCounterB == 1 && lastEventSettings != null && lastEventSettings.Width == 1280);
					CheckReturnedSnapshotIsCopy(check);

					bool nullApplied = DisplayManager.Apply(null, false);
					check("apply null rejected with error", !nullApplied && !string.IsNullOrEmpty(DisplayManager.LastError));
					check("apply null keeps current", DisplayManager.Current.Width == 1280 && DisplayManager.Current.Height == 720 && eventCounterA == 1 && eventCounterB == 1);

					DisplaySettings badValues = new DisplaySettings
					{
						Width = 10,
						Height = 99999,
						FullScreen = true,
						Borderless = true,
						ScaleMode = (DisplayScaleMode)999
					};
					bool appliedBad = DisplayManager.Apply(badValues, false);
					now = DisplayManager.Current;
					check("apply normalizes out-of-range values", appliedBad && now.Width == 320 && now.Height == 4320 && now.ScaleMode == DisplaySettings.DefaultScaleMode && now.FullScreen && now.Borderless);

					bool reset = DisplayManager.ResetToDefault(false);
					now = DisplayManager.Current;
					check("reset to default matches defaults", reset && now.SameValues(DisplayManager.CreateDefaultSettings()));
					check("changed event fired for each successful apply", eventCounterA == 3 && eventCounterB == 3);

					// 便利方法（全部 persist:false）
					bool setRes = DisplayManager.SetResolution(1024, 576, false);
					check("set resolution", setRes && DisplayManager.Current.Width == 1024 && DisplayManager.Current.Height == 576);
					bool setMode = DisplayManager.SetScaleMode(DisplayScaleMode.Crop, false);
					check("set scale mode", setMode && DisplayManager.Current.ScaleMode == DisplayScaleMode.Crop);
					DisplayManager.ResetToDefault(false);
					bool c1 = DisplayManager.CycleScaleMode(false);
					bool modeCrop = DisplayManager.Current.ScaleMode == DisplayScaleMode.Crop;
					bool c2 = DisplayManager.CycleScaleMode(false);
					bool modeInteger = DisplayManager.Current.ScaleMode == DisplayScaleMode.Integer;
					bool c3 = DisplayManager.CycleScaleMode(false);
					bool modeFit = DisplayManager.Current.ScaleMode == DisplayScaleMode.Fit;
					bool c4 = DisplayManager.CycleScaleMode(false);
					bool modeStretch = DisplayManager.Current.ScaleMode == DisplayScaleMode.Stretch;
					check("cycle scale mode order", c1 && modeCrop && c2 && modeInteger && c3 && modeFit && c4 && modeStretch);
#if ANDROID
					CheckAndroidWindowOptions(check);
#else
					CheckPcWindowOptions(check);
#endif

					// 无图形设备/无 App 时安全 no-op
					DisplayManager.OnWindowResized();
					DisplayManager.UpdateScreenScales();
					check("headless update safe", true);

					// ModDisplayApi 门面契约
					check("mod display api constants", ModDisplayApi.VirtualWidth == 800 && ModDisplayApi.VirtualHeight == 480);
					check("mod display api support flag", ModDisplayApi.SupportsWindowedMode == DisplayManager.SupportsWindowedMode);
					check("mod display api returns snapshots", ModDisplayApi.GetSettings() != null && ModDisplayApi.GetAvailableScaleModes() != null
						&& ModDisplayApi.GetAvailableScaleModes().Length == 4 && ModDisplayApi.GetAvailableResolutions() != null
						&& !string.IsNullOrEmpty(ModDisplayApi.ConfigPath));
					DisplaySettings apiTarget = new DisplaySettings
					{
						Width = 1024,
						Height = 576,
						FullScreen = false,
						Borderless = false,
						ScaleMode = DisplayScaleMode.Integer
					};
					bool apiApplied = ModDisplayApi.Apply(apiTarget, false);
					DisplaySettings apiNow = ModDisplayApi.GetSettings();
					check("mod display api apply", apiApplied && apiNow.Width == 1024 && apiNow.Height == 576 && apiNow.ScaleMode == DisplayScaleMode.Integer);
				}
				finally
				{
					DisplayManager.Changed -= throwingHandler;
					DisplayManager.Changed -= countingHandlerA;
					DisplayManager.Changed -= countingHandlerB;
				}

				bool restored = DisplayManager.Apply(DisplayManager.CreateDefaultSettings(), false);
				check("restore defaults after display self test", restored && DisplayManager.Current.SameValues(DisplayManager.CreateDefaultSettings()));
				if (!configExistedBefore)
				{
					check("persist false does not create config file", !File.Exists(DisplayManager.ConfigPath));
				}
			}
			catch (Exception ex)
			{
				failed++;
				error = ex.GetType().Name + ": " + ex.Message;
			}
			finally
			{
				DisplayManager.Changed -= throwingHandler;
				DisplayManager.Changed -= countingHandlerA;
				DisplayManager.Changed -= countingHandlerB;
				try
				{
					DisplayManager.Apply(DisplayManager.CreateDefaultSettings(), false);
				}
				catch
				{
				}
			}

			bool ok = failed == 0;
			theReport.AppendLine("显示设置/自由缩放自检: " + (ok ? "通过" : "失败！") + " (" + passed + " passed, " + failed + " failed)"
				+ (error != null ? " [" + error + "]" : (failed > 0 ? " [failed checks: " + string.Join(", ", failedNames.ToArray()) + "]" : "（Fit/Stretch/Crop/Integer 缩放与逆映射 / 裁剪矩阵 / JSON 容错 / 分辨率筛选 / 事件隔离）")));
			return ok;
		}

		private static void CheckReturnedSnapshotIsCopy(Action<string, bool> check)
		{
			DisplaySettings snapshot = DisplayManager.Current;
			snapshot.Width = 640;
			snapshot.ScaleMode = DisplayScaleMode.Integer;
			DisplaySettings again = DisplayManager.Current;
			check("current returns defensive copy", again.Width == 1280 && again.ScaleMode == DisplayScaleMode.Stretch);
		}

		private static void CheckPcWindowOptions(Action<string, bool> check)
		{
			DisplayManager.ResetToDefault(false);
			bool fsOn = DisplayManager.SetFullScreen(true, false);
			DisplaySettings now = DisplayManager.Current;
			check("pc set fullscreen true", fsOn && now.FullScreen);
			bool fsOff = DisplayManager.SetFullScreen(false, false);
			now = DisplayManager.Current;
			check("pc set fullscreen false", fsOff && !now.FullScreen);
			bool borderOn = DisplayManager.SetBorderless(true, false);
			now = DisplayManager.Current;
			check("pc set borderless true", borderOn && now.Borderless);
			bool toggled = DisplayManager.ToggleFullScreen(false);
			now = DisplayManager.Current;
			check("pc toggle fullscreen", toggled && now.FullScreen);
			bool toggledBack = DisplayManager.ToggleFullScreen(false);
			check("pc toggle fullscreen back", toggledBack && !DisplayManager.Current.FullScreen);
		}

		private static void CheckAndroidWindowOptions(Action<string, bool> check)
		{
			DisplayManager.ResetToDefault(false);
			bool toggled = DisplayManager.ToggleFullScreen(false);
			DisplaySettings now = DisplayManager.Current;
			check("android toggle fullscreen rejected stays fullscreen", !toggled && now.FullScreen && !now.Borderless);
			bool setFs = DisplayManager.SetFullScreen(false, false);
			now = DisplayManager.Current;
			check("android always normalized fullscreen", setFs && now.FullScreen && !now.Borderless);
			bool border = DisplayManager.SetBorderless(true, false);
			now = DisplayManager.Current;
			check("android borderless normalized off", border && now.FullScreen && !now.Borderless);
		}
	}
}
