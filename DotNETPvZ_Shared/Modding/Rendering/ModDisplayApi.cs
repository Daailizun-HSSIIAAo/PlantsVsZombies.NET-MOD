using System;
using Sexy;

namespace Lawn.Modding
{
	/// <summary>
	/// 面向 MOD 的统一显示设置入口：读写当前分辨率/全屏/缩放策略、枚举可用分辨率与缩放模式，
	/// 并订阅显示设置变更事件。所有坐标仍基于固定 800x480 逻辑画布。
	/// </summary>
	public static class ModDisplayApi
	{
		/// <summary>基准逻辑画布宽度（宽屏关闭时的虚拟宽度；运行时宽度见 RuntimeVirtualWidth）。</summary>
		public const int VirtualWidth = DisplayManager.VirtualWidth;
		public const int VirtualHeight = DisplayManager.VirtualHeight;

		/// <summary>当前运行时虚拟视口宽度：宽屏关闭时为 800，开启后随窗口宽高比与视口请求变化（如 853/960/1120）。</summary>
		public static int RuntimeVirtualWidth
		{
			get { return DisplayManager.RuntimeVirtualWidth; }
		}

		public static int RuntimeVirtualHeight
		{
			get { return DisplayManager.RuntimeVirtualHeight; }
		}

		/// <summary>宽屏开关（对应 display_settings.json 的 wideScreen，默认关闭）。</summary>
		public static bool WideScreenEnabled
		{
			get { return DisplayManager.Current.WideScreen; }
		}

		public static bool SetWideScreen(bool theWideScreen, bool thePersist)
		{
			return DisplayManager.SetWideScreen(theWideScreen, thePersist);
		}

		public static bool SupportsWindowedMode
		{
			get { return DisplayManager.SupportsWindowedMode; }
		}

		public static string ConfigPath
		{
			get { return DisplayManager.ConfigPath; }
		}

		public static string LastError
		{
			get { return DisplayManager.LastError; }
		}

		public static event Action<DisplaySettings> Changed
		{
			add { DisplayManager.Changed += value; }
			remove { DisplayManager.Changed -= value; }
		}

		public static DisplaySettings GetSettings()
		{
			return DisplayManager.Current;
		}

		public static DisplayResolution[] GetAvailableResolutions()
		{
			return DisplayManager.GetAvailableResolutions();
		}

		public static DisplayScaleMode[] GetAvailableScaleModes()
		{
			return DisplayManager.GetAvailableScaleModes();
		}

		public static bool Apply(DisplaySettings theSettings, bool thePersist)
		{
			return DisplayManager.Apply(theSettings, thePersist);
		}

		public static bool SetResolution(int theWidth, int theHeight, bool thePersist)
		{
			return DisplayManager.SetResolution(theWidth, theHeight, thePersist);
		}

		public static bool SetFullScreen(bool theFullScreen, bool thePersist)
		{
			return DisplayManager.SetFullScreen(theFullScreen, thePersist);
		}

		public static bool SetBorderless(bool theBorderless, bool thePersist)
		{
			return DisplayManager.SetBorderless(theBorderless, thePersist);
		}

		public static bool SetScaleMode(DisplayScaleMode theMode, bool thePersist)
		{
			return DisplayManager.SetScaleMode(theMode, thePersist);
		}

		public static bool ToggleFullScreen(bool thePersist)
		{
			return DisplayManager.ToggleFullScreen(thePersist);
		}

		public static bool CycleScaleMode(bool thePersist)
		{
			return DisplayManager.CycleScaleMode(thePersist);
		}

		public static bool ResetToDefault(bool thePersist)
		{
			return DisplayManager.ResetToDefault(thePersist);
		}
	}
}
