// ============================================================================
// 宽屏绘制辅助：全屏页面背景（标题/选卡/菜单/图鉴/商店等）在宽屏下的补边工具。
//
// * 不拉伸、不重复：背景图按原尺寸绘制后，超出图宽的右侧区域用最右列像素延展补齐；
// * 只对锚定在当前视口边缘的页面补边：横向排列在视口之外的分页（如主菜单右侧的
//   快速游戏页）不参与补边，否则其边缘像素会被拉伸覆盖当前页（宽屏主菜单背景错乱）。
// * 800×480 或素材宽度已覆盖虚拟视口时，不产生任何额外绘制（逐像素保持原版）。
// ============================================================================
using System;

namespace Sexy
{
	internal static class ViewportDraw
	{
		/// <summary>当前虚拟视口宽度（宽屏关闭时为 800）。</summary>
		public static int VirtualWidth
		{
			get { return ViewportState.VirtualWidth; }
		}

		/// <summary>按原尺寸绘制整幅全屏背景图（widget 本地坐标原点即屏幕原点），并在右侧用最右列像素延展到虚拟视口右缘。</summary>
		internal static void DrawFullWidthImage(Graphics g, Image theImage, int theX, int theY)
		{
			if (g == null || theImage == null) return;
			g.DrawImage(theImage, theX, theY);
			ExtendEdges(g, theImage, theX, theX + theImage.mWidth, theY, 0, ViewportState.VirtualWidth, true);
		}

		/// <summary>
		/// 图像是否需要向右补边：图像左侧贴住/越过视口左缘（当前页锚定在左），且视口右侧超出图像右侧。
		/// 图像完全落在视口右侧（下一页滑入页）时返回 false。
		/// </summary>
		internal static bool ShouldExtendRight(int theLocalLeft, int theLocalRight, int theViewLeft, int theViewRight)
		{
			return theLocalLeft <= theViewLeft && theLocalRight > theViewLeft && theViewRight > theLocalRight;
		}

		/// <summary>
		/// 图像是否需要向左补边：图像右侧贴住/越过视口右缘，且图像左侧落在视口右缘以内（视口左缘在图像左侧）。
		/// </summary>
		internal static bool ShouldExtendLeft(int theLocalLeft, int theLocalRight, int theViewLeft, int theViewRight)
		{
			return theLocalLeft > theViewLeft && theLocalLeft < theViewRight && theLocalRight >= theViewRight;
		}

		/// <summary>
		/// 用背景图最右列/最左列像素补齐到视口边界（均为绘制本地坐标）。
		/// 背景图覆盖 [theLocalLeft, theLocalRight)，视口为 [theViewLeft, theViewRight)；未覆盖时无操作。
		/// theExtendLeft=false 用于横向分页共存的页面（主菜单/快速游戏），避免右侧滑入页反填当前页左侧。
		/// </summary>
		internal static void ExtendEdges(Graphics g, Image theImage, int theLocalLeft, int theLocalRight, int theY, int theViewLeft, int theViewRight, bool theExtendLeft = true)
		{
			if (g == null || theImage == null || theImage.mHeight <= 0) return;
			if (ShouldExtendRight(theLocalLeft, theLocalRight, theViewLeft, theViewRight))
			{
				TRect src = new TRect(Math.Max(0, theImage.mWidth - 1), 0, 1, theImage.mHeight);
				TRect dst = new TRect(theLocalRight, theY, theViewRight - theLocalRight, theImage.mHeight);
				g.DrawImage(theImage, dst, src);
			}
			if (theExtendLeft && ShouldExtendLeft(theLocalLeft, theLocalRight, theViewLeft, theViewRight))
			{
				TRect src2 = new TRect(0, 0, 1, theImage.mHeight);
				TRect dst2 = new TRect(theViewLeft, theY, theLocalLeft - theViewLeft, theImage.mHeight);
				g.DrawImage(theImage, dst2, src2);
			}
		}

		/// <summary>用纯色填充整条虚拟视口宽度的矩形（宽屏全屏遮罩/底条）。</summary>
		internal static void FillFullWidth(Graphics g, int theX, int theY, int theHeight, SexyColor theColor)
		{
			if (g == null) return;
			SexyColor old = g.GetColor();
			g.SetColor(theColor);
			g.FillRect(theX, theY, Math.Max(0, ViewportState.VirtualWidth - theX), theHeight);
			g.SetColor(old);
		}
	}
}
