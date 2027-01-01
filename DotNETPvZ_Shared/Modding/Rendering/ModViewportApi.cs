// ============================================================================
// 面向 MOD 的视口扩展 API（W-10）。
//
// * 仅当 MOD 显式调用 ExpandViewport / SetUiArea / UiAreaEdge / SetWorldView 时才生效，
//   关闭或卸载该 MOD 后自动恢复宿主原版布局（800×480，宽屏关闭时逐像素不变）。
// * 所有状态按 Owner（当前 MOD 上下文）隔离，随 MOD 卸载由 ModCleanupRegistry 自动清理。
// * 与宿主宽屏开关独立：宿主 display_settings.json 的 wideScreen 控制普通玩家；
//   MOD 的 ExpandViewport 可在宽屏关闭时仍按 min/max 宽高比扩展逻辑视口（用于 MOD 自带宽场景）。
// ============================================================================
using System;
using System.Collections.Generic;
using Sexy;

namespace Lawn.Modding
{
	/// <summary>世界可见矩形（虚拟画布像素坐标）。</summary>
	public struct ModViewportRect
	{
		public int X;
		public int Y;
		public int Width;
		public int Height;

		public ModViewportRect(int theX, int theY, int theWidth, int theHeight)
		{
			this.X = theX;
			this.Y = theY;
			this.Width = theWidth;
			this.Height = theHeight;
		}

		public int Right { get { return this.X + this.Width; } }
		public int Bottom { get { return this.Y + this.Height; } }
	}

	public static class ModViewportApi
	{
		private sealed class OwnerState
		{
			public bool Expand;
			public float MinAspect = ViewportState.MinAspect;
			public float MaxAspect = ViewportState.MaxAspect;
			public bool HasUiArea;
			public int UiWidth;
			public int UiHeight;
			public bool HasUiEdge;
			public ViewportUiEdge UiEdge = ViewportUiEdge.Right;
			public bool HasWorldView;
			public int ShiftX;
			public int ShiftY;
			public float Scale = 1f;
		}

		private static readonly Dictionary<string, OwnerState> sOwners = new Dictionary<string, OwnerState>(StringComparer.OrdinalIgnoreCase);
		private static readonly HashSet<string> sCleanupRegistered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		private static readonly object sLock = new object();
		private const string FallbackOwner = "mod_viewport_api";
		internal static string sTestOwnerOverride;

		private static string ResolveOwnerId()
		{
			if (!string.IsNullOrEmpty(sTestOwnerOverride)) return sTestOwnerOverride;
			string id = ModContext.CurrentOwnerId;
			return string.IsNullOrEmpty(id) ? FallbackOwner : id;
		}

		private static OwnerState GetOwnerLocked(string theOwnerId)
		{
			OwnerState state;
			if (!sOwners.TryGetValue(theOwnerId, out state))
			{
				state = new OwnerState();
				sOwners[theOwnerId] = state;
			}
			if (!sCleanupRegistered.Contains(theOwnerId) && theOwnerId != FallbackOwner)
			{
				sCleanupRegistered.Add(theOwnerId);
				string owner = theOwnerId;
				ModCleanupRegistry.Register(owner, delegate { RemoveOwner(owner); });
			}
			return state;
		}

		private static void RemoveOwner(string theOwnerId)
		{
			lock (sLock)
			{
				sOwners.Remove(theOwnerId);
				ApplyLocked();
			}
		}

		private static void ApplyLocked()
		{
			bool expand = false;
			float min = float.MaxValue;
			float max = float.MinValue;
			foreach (OwnerState st in sOwners.Values)
			{
				if (!st.Expand) continue;
				expand = true;
				if (st.MinAspect < min) min = st.MinAspect;
				if (st.MaxAspect > max) max = st.MaxAspect;
			}
			if (!expand) { min = ViewportState.MinAspect; max = ViewportState.MaxAspect; }

			int uiW = 0, uiH = 0;
			ViewportUiEdge edge = ViewportUiEdge.Right;
			int shiftX = 0, shiftY = 0;
			float scale = 1f;
			foreach (OwnerState st in sOwners.Values)
			{
				if (st.HasUiArea)
				{
					if (st.UiWidth > uiW) uiW = st.UiWidth;
					if (st.UiHeight > uiH) uiH = st.UiHeight;
				}
				if (st.HasUiEdge && st.UiEdge == ViewportUiEdge.Left) edge = ViewportUiEdge.Left;
				if (st.HasWorldView)
				{
					shiftX = st.ShiftX;
					shiftY = st.ShiftY;
					scale = st.Scale;
				}
			}
			ViewportState.SetModExpand(expand, min, max);
			ViewportState.SetUiArea(uiW, uiH);
			ViewportState.SetUiEdge(edge);
			ViewportState.SetWorldView(shiftX, shiftY, scale);
			DisplayManager.RefreshViewport();
		}

		/// <summary>请求扩展逻辑视口：窗口宽高比落在 [theMinAspect, theMaxAspect] 内时按比例扩展虚拟宽度（范围钳制到 5:4..4:1）。</summary>
		public static void ExpandViewport(float theMinAspect = ViewportState.MinAspect, float theMaxAspect = ViewportState.MaxAspect)
		{
			lock (sLock)
			{
				OwnerState st = GetOwnerLocked(ResolveOwnerId());
				st.Expand = true;
				st.MinAspect = theMinAspect;
				st.MaxAspect = theMaxAspect;
				ApplyLocked();
			}
		}

		/// <summary>指定 HUD/UI 区尺寸（逻辑像素）；右缘元素按该区域的右缘对齐。</summary>
		public static void SetUiArea(int theWidth, int theHeight = ViewportState.BaseHeight)
		{
			lock (sLock)
			{
				OwnerState st = GetOwnerLocked(ResolveOwnerId());
				st.HasUiArea = true;
				st.UiWidth = theWidth;
				st.UiHeight = theHeight;
				ApplyLocked();
			}
		}

		/// <summary>指定 HUD 右缘贴边方向：Right = UI 区右缘（默认，上限 16:9），Left = 屏幕右缘。</summary>
		public static void UiAreaEdge(ViewportUiEdge theEdge)
		{
			lock (sLock)
			{
				OwnerState st = GetOwnerLocked(ResolveOwnerId());
				st.HasUiEdge = true;
				st.UiEdge = theEdge == ViewportUiEdge.Left ? ViewportUiEdge.Left : ViewportUiEdge.Right;
				ApplyLocked();
			}
		}

		/// <summary>设置世界层平移（逻辑像素，正值向左移世界）与缩放（0.25..4）。</summary>
		public static void SetWorldView(int theShiftX, int theShiftY, float theScale = 1f)
		{
			lock (sLock)
			{
				OwnerState st = GetOwnerLocked(ResolveOwnerId());
				st.HasWorldView = true;
				st.ShiftX = theShiftX;
				st.ShiftY = theShiftY;
				st.Scale = theScale;
				ApplyLocked();
			}
		}

		/// <summary>撤销当前 MOD 的全部视口覆盖；其他 MOD 未覆盖时恢复宿主原版布局。</summary>
		public static void Reset()
		{
			RemoveOwner(ResolveOwnerId());
		}

		/// <summary>当前可见世界矩形（虚拟画布像素坐标，已应用世界平移与缩放）。</summary>
		public static ModViewportRect GetVisibleWorldRect()
		{
			int vw = ViewportState.VirtualWidth;
			int vh = ViewportState.VirtualHeight;
			float scale = ViewportState.WorldScale;
			if (scale <= 0f) scale = 1f;
			int w = (int)Math.Round(vw / scale);
			int h = (int)Math.Round(vh / scale);
			int x = (int)Math.Round(-ViewportState.WorldShiftX / scale);
			int y = (int)Math.Round(-ViewportState.WorldShiftY / scale);
			return new ModViewportRect(x, y, w, h);
		}

		public static int VirtualWidth { get { return ViewportState.VirtualWidth; } }
		public static int VirtualHeight { get { return ViewportState.VirtualHeight; } }
		public static bool ExpandActive { get { return ViewportState.ModExpandActive; } }
		public static int UiWidth { get { return ViewportState.UiWidth; } }
		public static int UiHeight { get { return ViewportState.UiHeight; } }
		public static int UiOffsetX { get { return ViewportState.UiOffsetX; } }
		public static ViewportUiEdge UiEdge { get { return ViewportState.UiEdge; } }
		public static int WorldShiftX { get { return ViewportState.WorldShiftX; } }
		public static int WorldShiftY { get { return ViewportState.WorldShiftY; } }
		public static float WorldScale { get { return ViewportState.WorldScale; } }
	}
}
