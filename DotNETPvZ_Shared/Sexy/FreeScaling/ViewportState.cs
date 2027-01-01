// ============================================================================
// 运行时视口状态（宽屏适配核心，Sexy 层内部状态）。
//
// * 虚拟画布高度固定 480；虚拟宽度由“窗口/后缓冲宽高比 + 宽屏能力开关”计算：
//   - 宽屏关闭（默认）：恒为 800（原版行为，逐像素不变）；
//   - 宽屏开启：virtualWidth = round(480 * clamp(windowAspect, minAspect, maxAspect))，
//     默认范围 [5:3, 21:9] → 800×480 / 853×480 (16:9) / 960×480 (18:9) / 1120×480 (21:9)；
//     窗口窄于 5:3（4:3 / 16:10）时保持 800 并由 ScreenScales.Fit 留黑边，不缩小实体。
// * HUD/UI 区：右缘元素按 UiWidth 的右缘贴边；默认策略为靠左、右缘上限 16:9（853），
//   21:9 时右缘元素停在 853 而不跑到屏幕尽头；UiEdge=Left 时贴屏幕右缘（随虚拟宽延伸）。
// * 世界镜头：WorldShiftX/Y 为世界层渲染与拾取的平移（逻辑像素），默认 0。
// ============================================================================
using System;

namespace Sexy
{
	/// <summary>HUD 贴边方向。</summary>
	public enum ViewportUiEdge
	{
		/// <summary>右缘元素对齐 UI 区右缘（默认：上限 16:9 对应 853 逻辑像素）。</summary>
		Right = 0,
		/// <summary>右缘元素对齐屏幕右缘（随虚拟宽度延伸到 21:9）。</summary>
		Left = 1
	}

	public static class ViewportState
	{
		public const int BaseWidth = 800;
		public const int BaseHeight = 480;
		/// <summary>UI 区右缘默认上限：16:9（480 × 16 / 9 ≈ 853）。</summary>
		public const int DefaultMaxUiWidth = 853;
		public const float MinAspect = 5f / 3f;
		public const float MaxAspect = 21f / 9f;
		/// <summary>MOD ExpandViewport 允许的最小/最大宽高比范围（5:4 .. 4:1）。</summary>
		public const float AspectLimitMin = 1.25f;
		public const float AspectLimitMax = 4f;

		private static int sVirtualWidth = BaseWidth;
		private static bool sHostWideEnabled;
		private static bool sModExpandActive;
		private static float sModMinAspect = MinAspect;
		private static float sModMaxAspect = MaxAspect;
		private static int sUiWidthOverride;
		private static int sUiHeightOverride;
		private static ViewportUiEdge sUiEdge = ViewportUiEdge.Right;
		private static int sWorldShiftX;
		private static int sWorldShiftY;
		private static float sWorldScale = 1f;
		private static int sSurfaceWidth = BaseWidth;
		private static int sSurfaceHeight = BaseHeight;
		private static int sRevision;

		/// <summary>状态修订号：任一视口相关状态变化时递增，供绘制缓存/测试判断是否需要刷新。</summary>
		public static int Revision
		{
			get { return sRevision; }
		}

		public static int VirtualWidth
		{
			get { return sVirtualWidth; }
		}

		public static int VirtualHeight
		{
			get { return BaseHeight; }
		}

		/// <summary>宿主显示设置中的宽屏开关（display_settings.json 的 wideScreen，默认 false）。</summary>
		public static bool HostWideEnabled
		{
			get { return sHostWideEnabled; }
		}

		/// <summary>MOD 是否通过 ExpandViewport 请求扩展视口。</summary>
		public static bool ModExpandActive
		{
			get { return sModExpandActive; }
		}

		/// <summary>宽屏能力是否生效：宿主开关开启或任意 MOD 请求扩展视口。</summary>
		public static bool WideActive
		{
			get { return sHostWideEnabled || sModExpandActive; }
		}

		public static float Aspect
		{
			get { return (float)sVirtualWidth / (float)BaseHeight; }
		}

		public static float MinAspectLimit
		{
			get { return sModExpandActive ? sModMinAspect : MinAspect; }
		}

		public static float MaxAspectLimit
		{
			get { return sModExpandActive ? sModMaxAspect : MaxAspect; }
		}

		/// <summary>UI 区宽度（逻辑像素）。决定右缘 HUD 元素的贴边位置。</summary>
		public static int UiWidth
		{
			get
			{
				int max = Math.Max(BaseWidth, sVirtualWidth);
				if (sUiWidthOverride > 0)
				{
					return Math.Max(BaseWidth, Math.Min(sUiWidthOverride, max));
				}
				if (sUiEdge == ViewportUiEdge.Left)
				{
					return max;
				}
				return Math.Min(max, DefaultMaxUiWidth);
			}
		}

		public static int UiHeight
		{
			get { return BaseHeight; }
		}

		public static ViewportUiEdge UiEdge
		{
			get { return sUiEdge; }
		}

		/// <summary>HUD 右缘相对 800 基准区的水平偏移；800×480 时恒为 0（逐像素保持原布局）。</summary>
		public static int UiOffsetX
		{
			get { return UiWidth - BaseWidth; }
		}

		public static int WorldShiftX
		{
			get { return sWorldShiftX; }
		}

		public static int WorldShiftY
		{
			get { return sWorldShiftY; }
		}

		public static float WorldScale
		{
			get { return sWorldScale; }
		}

		/// <summary>
		/// 纯函数：按窗口/后缓冲尺寸、宽屏开关与宽高比范围计算虚拟宽度。
		/// 宽屏关闭或窗口窄于 minAspect 时返回 800；宽于 maxAspect 时钳制到 maxAspect。
		/// </summary>
		public static int ComputeVirtualWidthFor(int theSurfaceWidth, int theSurfaceHeight, bool theWideEnabled, float theMinAspect, float theMaxAspect)
		{
			if (!theWideEnabled) return BaseWidth;
			if (theSurfaceWidth <= 0 || theSurfaceHeight <= 0) return BaseWidth;
			float min = theMinAspect > 0f ? theMinAspect : MinAspect;
			float max = theMaxAspect > 0f ? theMaxAspect : MaxAspect;
			if (max < min) max = min;
			float aspect = (float)theSurfaceWidth / (float)theSurfaceHeight;
			if (aspect < min) return BaseWidth;
			if (aspect > max) aspect = max;
			int width = (int)Math.Round((double)BaseHeight * (double)aspect, MidpointRounding.AwayFromZero);
			int maxWidth = (int)Math.Ceiling((double)BaseHeight * (double)max);
			if (width < BaseWidth) width = BaseWidth;
			if (width > maxWidth) width = maxWidth;
			return width;
		}

		/// <summary>纯函数：当前生效状态下的虚拟宽度。</summary>
		public static int ComputeVirtualWidth(int theSurfaceWidth, int theSurfaceHeight)
		{
			return ComputeVirtualWidthFor(theSurfaceWidth, theSurfaceHeight, WideActive, MinAspectLimit, MaxAspectLimit);
		}

		/// <summary>窗口宽高比是否落在视口范围内（范围外由缩放策略补黑边）。</summary>
		public static bool IsAspectClamped(int theSurfaceWidth, int theSurfaceHeight)
		{
			if (!WideActive || theSurfaceWidth <= 0 || theSurfaceHeight <= 0) return false;
			float aspect = (float)theSurfaceWidth / (float)theSurfaceHeight;
			return aspect < MinAspectLimit - 0.0001f || aspect > MaxAspectLimit + 0.0001f;
		}

		/// <summary>DisplayManager 每次刷新缩放时调用：记录宿主宽屏开关与表面尺寸并重算虚拟宽度。</summary>
		public static int ApplySurface(int theSurfaceWidth, int theSurfaceHeight, bool theHostWideEnabled)
		{
			sHostWideEnabled = theHostWideEnabled;
			sSurfaceWidth = theSurfaceWidth > 0 ? theSurfaceWidth : BaseWidth;
			sSurfaceHeight = theSurfaceHeight > 0 ? theSurfaceHeight : BaseHeight;
			return Recompute();
		}

		/// <summary>按最近一次表面尺寸重算虚拟宽度；返回新的虚拟宽度。</summary>
		public static int Recompute()
		{
			int next = ComputeVirtualWidth(sSurfaceWidth, sSurfaceHeight);
			if (next != sVirtualWidth)
			{
				sVirtualWidth = next;
				sRevision++;
			}
			return sVirtualWidth;
		}

		// ---------- MOD 视口覆盖（由 ModViewportApi 汇总 Owner 状态后写入） ----------

		internal static void SetModExpand(bool theActive, float theMinAspect, float theMaxAspect)
		{
			sModExpandActive = theActive;
			if (theActive)
			{
				float min = Math.Max(AspectLimitMin, Math.Min(AspectLimitMax, theMinAspect));
				float max = Math.Max(AspectLimitMin, Math.Min(AspectLimitMax, theMaxAspect));
				if (max < min) max = min;
				sModMinAspect = min;
				sModMaxAspect = max;
			}
			else
			{
				sModMinAspect = MinAspect;
				sModMaxAspect = MaxAspect;
			}
			sRevision++;
			Recompute();
		}

		internal static void SetUiArea(int theWidth, int theHeight)
		{
			sUiWidthOverride = theWidth > 0 ? Math.Min(theWidth, (int)Math.Ceiling(BaseHeight * AspectLimitMax)) : 0;
			sUiHeightOverride = theHeight > 0 ? Math.Min(theHeight, BaseHeight) : BaseHeight;
			sRevision++;
		}

		internal static void SetUiEdge(ViewportUiEdge theEdge)
		{
			sUiEdge = theEdge == ViewportUiEdge.Left ? ViewportUiEdge.Left : ViewportUiEdge.Right;
			sRevision++;
		}

		internal static void SetWorldView(int theShiftX, int theShiftY, float theScale)
		{
			sWorldShiftX = theShiftX;
			sWorldShiftY = theShiftY;
			if (float.IsNaN(theScale) || theScale <= 0f) theScale = 1f;
			sWorldScale = Math.Max(0.25f, Math.Min(4f, theScale));
			sRevision++;
		}

		internal static void ResetModOverrides()
		{
			sModExpandActive = false;
			sModMinAspect = MinAspect;
			sModMaxAspect = MaxAspect;
			sUiWidthOverride = 0;
			sUiHeightOverride = 0;
			sUiEdge = ViewportUiEdge.Right;
			sWorldShiftX = 0;
			sWorldShiftY = 0;
			sWorldScale = 1f;
			sRevision++;
			Recompute();
		}

		/// <summary>测试与关闭宽屏时恢复默认状态。</summary>
		internal static void ResetAll()
		{
			sHostWideEnabled = false;
			sSurfaceWidth = BaseWidth;
			sSurfaceHeight = BaseHeight;
			ResetModOverrides();
			if (sVirtualWidth != BaseWidth)
			{
				sVirtualWidth = BaseWidth;
				sRevision++;
			}
		}
	}
}
