using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Sexy
{
	/// <summary>
	/// 统一显示设置管理器：负责 display_settings.json 的读取/校验/保存，
	/// 把分辨率、全屏、无边框和缩放策略应用到 MonoGame 窗口与 ScreenScales。
	/// PC（DX/GL）与 Android 共用同一套逻辑，平台差异仅在 ApplyToDevice 与配置路径。
	/// </summary>
	public static class DisplayManager
	{
		public const string ConfigFileName = "display_settings.json";
		public const int VirtualWidth = 800;
		public const int VirtualHeight = 480;

		private static DisplaySettings sCurrent = new DisplaySettings();
		private static bool sInitialized;
		private static bool sApplying;
		private static string sConfigPath;
		private static string sLastError = string.Empty;

		/// <summary>当前已应用的显示设置副本。</summary>
		public static DisplaySettings Current
		{
			get
			{
				if (!sInitialized)
				{
					return CreateDefaultSettings();
				}
				return sCurrent.Clone();
			}
		}

		public static bool IsInitialized
		{
			get { return sInitialized; }
		}

		public static string LastError
		{
			get { return sLastError ?? string.Empty; }
		}

		public static string ConfigPath
		{
			get
			{
				if (string.IsNullOrEmpty(sConfigPath))
				{
					sConfigPath = ResolveConfigPath();
				}
				return sConfigPath;
			}
		}

		/// <summary>Android 上系统强制全屏，且无边框窗口选项不适用。</summary>
		public static bool SupportsWindowedMode
		{
			get
			{
#if ANDROID
				return false;
#else
				return true;
#endif
			}
		}

		/// <summary>运行时显示设置应用成功后触发；订阅者收到当前设置的副本。</summary>
		public static event Action<DisplaySettings> Changed;

		/// <summary>默认显示设置：PC 为 1600x960 窗口 + 拉伸填满；Android 为全屏 + 当前设备分辨率。</summary>
		public static DisplaySettings CreateDefaultSettings()
		{
			DisplaySettings settings = new DisplaySettings();
#if ANDROID
			settings.FullScreen = true;
			settings.Borderless = false;
			try
			{
				GraphicsAdapter adapter = GraphicsAdapter.DefaultAdapter;
				if (adapter != null && adapter.CurrentDisplayMode != null)
				{
					settings.Width = adapter.CurrentDisplayMode.Width;
					settings.Height = adapter.CurrentDisplayMode.Height;
				}
			}
			catch
			{
			}
#endif
			settings.Normalize();
			NormalizeForPlatform(settings);
			return settings;
		}

		public static DisplayScaleMode[] GetAvailableScaleModes()
		{
			return new DisplayScaleMode[]
			{
				DisplayScaleMode.Fit,
				DisplayScaleMode.Stretch,
				DisplayScaleMode.Crop,
				DisplayScaleMode.Integer
			};
		}

		/// <summary>可用分辨率列表（去重、过滤并排序）；供设置对话框与 MOD API 使用。</summary>
		public static DisplayResolution[] GetAvailableResolutions()
		{
			List<DisplayResolution> candidates = new List<DisplayResolution>();
			try
			{
				GraphicsAdapter adapter = GraphicsAdapter.DefaultAdapter;
				if (adapter != null)
				{
					DisplayMode current = adapter.CurrentDisplayMode;
					if (current != null)
					{
						candidates.Add(new DisplayResolution(current.Width, current.Height));
					}
					DisplayModeCollection modes = adapter.SupportedDisplayModes;
					if (modes != null)
					{
						foreach (DisplayMode mode in modes)
						{
							if (mode != null)
							{
								candidates.Add(new DisplayResolution(mode.Width, mode.Height));
							}
						}
					}
				}
			}
			catch
			{
			}
			candidates.Add(new DisplayResolution(800, 480));
			candidates.Add(new DisplayResolution(1024, 576));
			candidates.Add(new DisplayResolution(1280, 720));
			candidates.Add(new DisplayResolution(1366, 768));
			candidates.Add(new DisplayResolution(1600, 900));
			candidates.Add(new DisplayResolution(1600, 960));
			candidates.Add(new DisplayResolution(1920, 1080));
			candidates.Add(new DisplayResolution(1920, 1200));
			candidates.Add(new DisplayResolution(2560, 1440));
			candidates.Add(new DisplayResolution(3840, 2160));
			DisplaySettings active = sInitialized ? sCurrent : CreateDefaultSettings();
			DisplayResolution currentRes = new DisplayResolution(active.Width, active.Height);
			return FilterAndSortResolutions(candidates, currentRes,
				DisplaySettings.MinWidth, DisplaySettings.MinHeight,
				DisplaySettings.MaxWidth, DisplaySettings.MaxHeight);
		}

		/// <summary>
		/// 纯函数分辨率筛选：过滤越界候选、去重、按面积升序排序，并始终保留当前分辨率
		/// （即使当前值不在候选/范围内，避免切换列表时丢失当前项）。
		/// </summary>
		public static DisplayResolution[] FilterAndSortResolutions(
			IEnumerable<DisplayResolution> theCandidates,
			DisplayResolution theCurrent,
			int theMinWidth,
			int theMinHeight,
			int theMaxWidth,
			int theMaxHeight)
		{
			List<DisplayResolution> list = new List<DisplayResolution>();
			if (theCandidates != null)
			{
				foreach (DisplayResolution res in theCandidates)
				{
					if (res.Width <= 0 || res.Height <= 0) continue;
					if (res.Width < theMinWidth || res.Height < theMinHeight) continue;
					if (res.Width > theMaxWidth || res.Height > theMaxHeight) continue;
					if (!list.Contains(res)) list.Add(res);
				}
			}
			if (theCurrent.Width > 0 && theCurrent.Height > 0 && !list.Contains(theCurrent))
			{
				list.Add(theCurrent);
			}
			list.Sort(delegate(DisplayResolution a, DisplayResolution b)
			{
				long areaA = (long)a.Width * (long)a.Height;
				long areaB = (long)b.Width * (long)b.Height;
				int cmp = areaA.CompareTo(areaB);
				if (cmp != 0) return cmp;
				cmp = a.Width.CompareTo(b.Width);
				if (cmp != 0) return cmp;
				return a.Height.CompareTo(b.Height);
			});
			return list.ToArray();
		}

		/// <summary>
		/// 启动时调用一次：读取 display_settings.json（缺失/损坏则回退默认值），
		/// 应用到窗口与 ScreenScales，并触发一次 Changed 以便 MOD 同步初始状态。
		/// </summary>
		public static void Initialize()
		{
			sLastError = string.Empty;
			sInitialized = false;
			string json = null;
			string path = ConfigPath;
			try
			{
				if (File.Exists(path))
				{
					json = File.ReadAllText(path, Encoding.UTF8);
				}
			}
			catch (Exception ex)
			{
				sLastError = "读取显示配置失败: " + ex.Message;
			}

			DisplaySettings loaded = null;
			if (!string.IsNullOrEmpty(json))
			{
				string parseError;
				loaded = DisplaySettings.ParseJson(json, out parseError);
				if (loaded == null)
				{
					sLastError = "解析显示配置失败，已使用默认设置: " + (parseError ?? "unknown error");
				}
			}
			if (loaded == null)
			{
				loaded = CreateDefaultSettings();
			}
			else
			{
				loaded.Normalize();
				NormalizeForPlatform(loaded);
			}

			sCurrent = loaded;
			sInitialized = true;
			sApplying = true;
			try
			{
				ApplyToDevice(sCurrent);
				UpdateScreenScales();
			}
			catch (Exception ex)
			{
				sLastError = "应用显示设置失败，已使用默认设置: " + ex.Message;
				sCurrent = CreateDefaultSettings();
				try
				{
					ApplyToDevice(sCurrent);
					UpdateScreenScales();
				}
				catch (Exception fallbackEx)
				{
					sLastError = sLastError + "; 默认设置应用失败: " + fallbackEx.Message;
				}
			}
			finally
			{
				sApplying = false;
			}
			RaiseChanged();
		}

		/// <summary>应用并校验一组新设置；persist 为 true 时写入 display_settings.json。</summary>
		public static bool Apply(DisplaySettings theSettings, bool thePersist)
		{
			if (theSettings == null)
			{
				sLastError = "显示设置为空";
				return false;
			}
			DisplaySettings next = theSettings.Clone();
			next.Normalize();
			NormalizeForPlatform(next);

			if (!sInitialized)
			{
				sInitialized = true;
				sCurrent = CreateDefaultSettings();
			}
			DisplaySettings previous = sCurrent.Clone();
			sLastError = string.Empty;
			sApplying = true;
			bool success = true;
			try
			{
				sCurrent = next;
				ApplyToDevice(next);
				UpdateScreenScales();
			}
			catch (Exception ex)
			{
				success = false;
				sLastError = "应用显示设置失败: " + ex.Message;
				sCurrent = previous;
				try
				{
					ApplyToDevice(previous);
					UpdateScreenScales();
				}
				catch
				{
				}
			}
			finally
			{
				sApplying = false;
			}
			if (!success)
			{
				return false;
			}
			if (thePersist && !SaveSettings(next))
			{
				// 应用已成功但配置未能落盘：保留错误信息供调用方提示。
			}
			RaiseChanged();
			return true;
		}

		public static bool SetResolution(int theWidth, int theHeight, bool thePersist)
		{
			DisplaySettings next = Current;
			next.Width = theWidth;
			next.Height = theHeight;
			return Apply(next, thePersist);
		}

		public static bool SetFullScreen(bool theFullScreen, bool thePersist)
		{
			DisplaySettings next = Current;
			next.FullScreen = theFullScreen;
			return Apply(next, thePersist);
		}

		public static bool SetBorderless(bool theBorderless, bool thePersist)
		{
			DisplaySettings next = Current;
			next.Borderless = theBorderless;
			return Apply(next, thePersist);
		}

		public static bool SetScaleMode(DisplayScaleMode theMode, bool thePersist)
		{
			DisplaySettings next = Current;
			next.ScaleMode = theMode;
			return Apply(next, thePersist);
		}

		/// <summary>切换宽屏适配开关（默认关闭）；开启后按窗口宽高比扩展虚拟视口宽度。</summary>
		public static bool SetWideScreen(bool theWideScreen, bool thePersist)
		{
			DisplaySettings next = Current;
			next.WideScreen = theWideScreen;
			return Apply(next, thePersist);
		}

		/// <summary>当前运行时虚拟视口宽度（宽屏关闭时为 800；开启后随窗口宽高比与 MOD 视口请求变化）。</summary>
		public static int RuntimeVirtualWidth
		{
			get { return ViewportState.VirtualWidth; }
		}

		/// <summary>当前运行时虚拟视口高度（恒为 480）。</summary>
		public static int RuntimeVirtualHeight
		{
			get { return ViewportState.VirtualHeight; }
		}

		public static bool ToggleFullScreen(bool thePersist)
		{
			if (!SupportsWindowedMode)
			{
				return false;
			}
			DisplaySettings next = Current;
			next.FullScreen = !next.FullScreen;
			return Apply(next, thePersist);
		}

		public static bool CycleScaleMode(bool thePersist)
		{
			DisplaySettings next = Current;
			switch (next.ScaleMode)
			{
				case DisplayScaleMode.Fit: next.ScaleMode = DisplayScaleMode.Stretch; break;
				case DisplayScaleMode.Stretch: next.ScaleMode = DisplayScaleMode.Crop; break;
				case DisplayScaleMode.Crop: next.ScaleMode = DisplayScaleMode.Integer; break;
				default: next.ScaleMode = DisplayScaleMode.Fit; break;
			}
			return Apply(next, thePersist);
		}

		public static bool ResetToDefault(bool thePersist)
		{
			return Apply(CreateDefaultSettings(), thePersist);
		}

		/// <summary>读取配置文件并返回校验后的设置；失败时返回默认设置并将错误写入 theError。</summary>
		public static DisplaySettings LoadSettings(out string theError)
		{
			theError = null;
			DisplaySettings result = null;
			try
			{
				if (File.Exists(ConfigPath))
				{
					string json = File.ReadAllText(ConfigPath, Encoding.UTF8);
					string parseError;
					result = DisplaySettings.ParseJson(json, out parseError);
					if (result == null)
					{
						theError = parseError;
					}
				}
			}
			catch (Exception ex)
			{
				theError = ex.Message;
			}
			if (result == null)
			{
				result = CreateDefaultSettings();
			}
			else
			{
				result.Normalize();
				NormalizeForPlatform(result);
			}
			return result;
		}

		/// <summary>把设置写入 display_settings.json（自动创建目录）。</summary>
		public static bool SaveSettings(DisplaySettings theSettings)
		{
			if (theSettings == null)
			{
				sLastError = "显示设置为空";
				return false;
			}
			DisplaySettings copy = theSettings.Clone();
			copy.Normalize();
			NormalizeForPlatform(copy);
			try
			{
				string path = ConfigPath;
				string dir = Path.GetDirectoryName(path);
				if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
				{
					Directory.CreateDirectory(dir);
				}
				File.WriteAllText(path, copy.ToJson() + Environment.NewLine, new UTF8Encoding(false));
				return true;
			}
			catch (Exception ex)
			{
				sLastError = "保存显示配置失败: " + ex.Message;
				return false;
			}
		}

		/// <summary>窗口尺寸变化回调（各平台 Main.OnResize 调用）：按当前策略刷新缩放。</summary>
		public static void OnWindowResized()
		{
			if (!sInitialized || sApplying)
			{
				return;
			}
			UpdateScreenScales();
		}

		/// <summary>
		/// 按当前分辨率与缩放策略刷新 ScreenScales（无图形设备时按配置尺寸计算）。
		/// 宽屏开启时虚拟宽度随窗口宽高比变化（5:3..21:9，窄于 5:3 保持 800 + Fit 黑边）；
		/// 虚拟尺寸变化时同步到 App（OnViewportMetricsChanged 重建控件尺寸）。
		/// </summary>
		public static void UpdateScreenScales()
		{
			SexyAppBase app = GlobalStaticVars.gSexyAppBase;
			int width = 0;
			int height = 0;
			GetSurfaceSize(out width, out height);
			// 即使无 App（无头自检）也更新视口状态，便于 MOD 视口 API 与测试查询。
			DisplaySettings settings = sCurrent ?? CreateDefaultSettings();
			int virtualWidth = ViewportState.ApplySurface(width, height, settings.WideScreen);
			if (app == null || app.mScreenScales == null)
			{
				return;
			}
			DisplayScaleMode mode = settings.ScaleMode;
			if (ViewportState.WideActive)
			{
				// 宽屏开启后虚拟宽高比已匹配窗口：默认 Stretch 退化为等比 Fit（避免取整造成的轻微非等比拉伸）；
				// 窗口宽高比被钳制（窄于 minAspect 或宽于 maxAspect）时由 Fit 补黑边并保持实体像素不缩小。
				if (mode == DisplayScaleMode.Stretch || ViewportState.IsAspectClamped(width, height))
				{
					mode = DisplayScaleMode.Fit;
				}
			}
			app.mScreenScales.Init(width, height, virtualWidth, ViewportState.VirtualHeight, mode);
			if (app.mWidth != virtualWidth || app.mHeight != ViewportState.VirtualHeight)
			{
				app.OnViewportMetricsChanged(virtualWidth, ViewportState.VirtualHeight);
			}
		}

		/// <summary>MOD 视口 API 修改 ViewportState 后刷新缩放与虚拟尺寸。</summary>
		public static void RefreshViewport()
		{
			if (!sInitialized)
			{
				// 尚未初始化时仍按默认配置刷新状态（仅重算 ViewportState，不写配置）。
			}
			UpdateScreenScales();
		}

		private static void GetSurfaceSize(out int theWidth, out int theHeight)
		{
			theWidth = 0;
			theHeight = 0;
			try
			{
				// 输入（Mouse.GetState）与最终可见画面都以窗口客户区为准：
				// 当请求的窗口分辨率超过显示器工作区时，Windows 会裁剪客户区而后台缓冲仍保持原尺寸，
				// 此时必须以 ClientBounds 计算 ScreenScales，否则绘制与点击映射错位、按钮点不上。
				GameWindow window = SexyAppBase.XnaGame != null ? SexyAppBase.XnaGame.Window : null;
				if (window != null)
				{
					Rectangle bounds = window.ClientBounds;
					if (bounds.Width > 0 && bounds.Height > 0)
					{
						theWidth = bounds.Width;
						theHeight = bounds.Height;
					}
				}
				if (theWidth <= 0 || theHeight <= 0)
				{
					GraphicsDeviceManager gdm = GraphicsState.mGraphicsDeviceManager;
					if (gdm != null && gdm.GraphicsDevice != null)
					{
						PresentationParameters pp = gdm.GraphicsDevice.PresentationParameters;
						if (pp != null && pp.BackBufferWidth > 0 && pp.BackBufferHeight > 0)
						{
							theWidth = pp.BackBufferWidth;
							theHeight = pp.BackBufferHeight;
						}
					}
				}
			}
			catch
			{
			}
			if (theWidth <= 0 || theHeight <= 0)
			{
				theWidth = Math.Max(1, sCurrent.Width);
				theHeight = Math.Max(1, sCurrent.Height);
			}
		}

		/// <summary>
		/// 读取主显示器工作区尺寸（排除任务栏）；优先使用 WinForms Screen.WorkingArea，
		/// 通过反射避免 GL 工程引入 WinForms 编译依赖，失败时回退到桌面分辨率。
		/// </summary>
		private static bool TryGetWorkAreaSize(out int theWidth, out int theHeight)
		{
			theWidth = 0;
			theHeight = 0;
#if !ANDROID
			try
			{
				Type screenType = Type.GetType("System.Windows.Forms.Screen, System.Windows.Forms", false);
				if (screenType != null)
				{
					PropertyInfo primaryProp = screenType.GetProperty("PrimaryScreen", BindingFlags.Public | BindingFlags.Static);
					object primary = primaryProp != null ? primaryProp.GetValue(null, null) : null;
					if (primary != null)
					{
						PropertyInfo workProp = screenType.GetProperty("WorkingArea", BindingFlags.Public | BindingFlags.Instance);
						object work = workProp != null ? workProp.GetValue(primary, null) : null;
						if (work != null)
						{
							PropertyInfo wProp = work.GetType().GetProperty("Width");
							PropertyInfo hProp = work.GetType().GetProperty("Height");
							if (wProp != null && hProp != null)
							{
								theWidth = (int)wProp.GetValue(work, null);
								theHeight = (int)hProp.GetValue(work, null);
								if (theWidth > 0 && theHeight > 0)
								{
									return true;
								}
							}
						}
					}
				}
			}
			catch
			{
			}
			int desktopWidth;
			int desktopHeight;
			if (TryGetDisplayResolution(out desktopWidth, out desktopHeight))
			{
				theWidth = desktopWidth;
				theHeight = desktopHeight;
				return true;
			}
#endif
			return false;
		}

		private static void ApplyToDevice(DisplaySettings theSettings)
		{
			GraphicsDeviceManager gdm = GraphicsState.mGraphicsDeviceManager;
			if (gdm == null)
			{
				return;
			}
#if ANDROID
			theSettings.FullScreen = true;
			theSettings.Borderless = false;
#endif
			GameWindow window = SexyAppBase.XnaGame != null ? SexyAppBase.XnaGame.Window : null;
			if (gdm.GraphicsDevice == null)
			{
				ApplyWindowStyle(window, theSettings);
				return;
			}
#if !ANDROID
			// PC 全屏统一使用“无边框窗口全屏（桌面分辨率）”而不是硬件显示模式切换：
			// 1. DX 硬件全屏会切换系统桌面分辨率，且 WinForms 窗口可能仍停留在旧坐标，
			//    导致 Mouse.GetState 的客户区坐标与画面错位、点击失效；
			// 2. 全屏时按桌面分辨率设置后缓冲，使窗口、后缓冲、ScreenScales 与鼠标坐标一致；
			// 3. 退出全屏后按保存的窗口尺寸恢复窗口化。
			gdm.HardwareModeSwitch = false;
			int targetWidth = theSettings.Width;
			int targetHeight = theSettings.Height;
			if (theSettings.FullScreen)
			{
				int displayWidth;
				int displayHeight;
				if (TryGetDisplayResolution(out displayWidth, out displayHeight))
				{
					targetWidth = displayWidth;
					targetHeight = displayHeight;
				}
			}
			else
			{
				// 窗口化分辨率不得超过显示器工作区（扣除窗口边框/标题栏），否则 Windows 会裁剪窗口，
				// 使后缓冲与客户区尺寸不一致，造成画面裁切与鼠标点击错位（表现为“切换设置后按钮点不上”）。
				int workWidth;
				int workHeight;
				if (TryGetWorkAreaSize(out workWidth, out workHeight))
				{
					int borderX = theSettings.Borderless ? 0 : 32;
					int borderY = theSettings.Borderless ? 0 : 64;
					int maxWidth = Math.Max(DisplaySettings.MinWidth, workWidth - borderX);
					int maxHeight = Math.Max(DisplaySettings.MinHeight, workHeight - borderY);
					targetWidth = Math.Min(targetWidth, maxWidth);
					targetHeight = Math.Min(targetHeight, maxHeight);
				}
			}
			gdm.PreferredBackBufferWidth = targetWidth;
			gdm.PreferredBackBufferHeight = targetHeight;
#else
			gdm.PreferredBackBufferWidth = theSettings.Width;
			gdm.PreferredBackBufferHeight = theSettings.Height;
#endif
			gdm.IsFullScreen = theSettings.FullScreen;
			gdm.ApplyChanges();
			// 窗口边框/可缩放状态必须在 ApplyChanges 之后再应用：
			// GL(SDL) 在窗口处于全屏状态时会忽略 SDL_SetWindowBordered，
			// 若退出全屏前调用，退出后窗口仍保持无边框；DX 同样在此统一恢复窗口样式。
			ApplyWindowStyle(window, theSettings);
		}

		private static void ApplyWindowStyle(GameWindow window, DisplaySettings theSettings)
		{
#if !ANDROID
			if (window == null)
			{
				return;
			}
			// 全屏使用无边框最大化窗口实现，保持 IsBorderless=true，
			// 避免全屏中再次应用设置（如切换缩放策略）时把窗口恢复成带标题栏导致客户区/鼠标坐标错位。
			bool wantBorderless = theSettings.FullScreen || theSettings.Borderless;
			bool wantResizing = !theSettings.FullScreen && !theSettings.Borderless;
			// 不比较旧值直接设置：GL 的 IsBorderless 在全屏期间对 SDL 的调用会被忽略，
			// 退出全屏后需要再次调用才能正确设置 SDL_WINDOW_BORDERLESS 标志（DX setter 自带去重）。
			window.IsBorderless = wantBorderless;
			if (window.AllowUserResizing != wantResizing)
			{
				window.AllowUserResizing = wantResizing;
			}
#endif
		}

		/// <summary>当前生效的显示分辨率：全屏为桌面分辨率，窗口化为配置的窗口尺寸。</summary>
		public static DisplayResolution GetCurrentDisplayResolution()
		{
			if (sInitialized && sCurrent.FullScreen)
			{
				int width;
				int height;
				if (TryGetDisplayResolution(out width, out height))
				{
					return new DisplayResolution(width, height);
				}
			}
			DisplaySettings active = sInitialized ? sCurrent : CreateDefaultSettings();
			return new DisplayResolution(active.Width, active.Height);
		}

		/// <summary>读取主显示器当前分辨率；失败时返回 false 并回退到配置尺寸。</summary>
		public static bool TryGetDisplayResolution(out int theWidth, out int theHeight)
		{
			theWidth = 0;
			theHeight = 0;
			try
			{
				DisplayMode mode = null;
				GraphicsDeviceManager gdm = GraphicsState.mGraphicsDeviceManager;
				if (gdm != null && gdm.GraphicsDevice != null)
				{
					mode = gdm.GraphicsDevice.Adapter.CurrentDisplayMode;
				}
				if (mode == null)
				{
					GraphicsAdapter adapter = GraphicsAdapter.DefaultAdapter;
					if (adapter != null)
					{
						mode = adapter.CurrentDisplayMode;
					}
				}
				if (mode != null && mode.Width > 0 && mode.Height > 0)
				{
					theWidth = mode.Width;
					theHeight = mode.Height;
					return true;
				}
			}
			catch
			{
			}
			return false;
		}

		private static void NormalizeForPlatform(DisplaySettings theSettings)
		{
#if ANDROID
			theSettings.FullScreen = true;
			theSettings.Borderless = false;
#endif
		}

		private static void RaiseChanged()
		{
			Action<DisplaySettings> handler = Changed;
			if (handler == null)
			{
				return;
			}
			DisplaySettings snapshot = sCurrent.Clone();
			foreach (Action<DisplaySettings> single in handler.GetInvocationList())
			{
				try
				{
					single(snapshot.Clone());
				}
				catch
				{
				}
			}
		}

		private static string ResolveConfigPath()
		{
#if ANDROID
			try
			{
				Android.Content.Context context = Android.App.Application.Context;
				Java.IO.File external = context.GetExternalFilesDir(null);
				string baseDir = external != null ? external.AbsolutePath : context.FilesDir.AbsolutePath;
				return Path.Combine(baseDir, ConfigFileName);
			}
			catch
			{
				return ConfigFileName;
			}
#else
			string baseDir = AppDomain.CurrentDomain.BaseDirectory;
			if (string.IsNullOrEmpty(baseDir))
			{
				baseDir = Environment.CurrentDirectory;
			}
			return Path.Combine(baseDir, ConfigFileName);
#endif
		}
	}
}
