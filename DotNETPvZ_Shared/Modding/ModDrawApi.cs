// ============================================================================
// PvZ.NET MOD 绘制门面 —— 让外部 MOD 无需引用 internal 类型即可绘制覆盖层
//
// 背景：Sexy 层的 Graphics/GlobalStaticVars/Resources 等均为 internal，
//   外部 MOD 程序集编译期不可见。本门面把 MOD 常用的绘制原语包装为
//   仅使用 public 类型（string/int/SexyColor/DrawStringJustification）的
//   静态方法，MOD 在 ModEvents.UIDraw 订阅里直接调用即可。
//
// 注意：调用点必须处于一帧的 BeginFrame/EndFrame 之间（UIDraw 事件已保证）。
// ============================================================================
using Sexy;
using Sexy.TodLib;

namespace Lawn.Modding
{
	/// <summary>MOD 绘制门面（覆盖层 UI 用）。</summary>
	public static class ModDrawApi
	{
		/// <summary>填充矩形。</summary>
		public static void FillRect(int theX, int theY, int theWidth, int theHeight, SexyColor theColor)
		{
			Sexy.Graphics g = GlobalStaticVars.g;
			if (g == null)
			{
				return;
			}
			g.SetColor(theColor.Color, false);
			g.FillRect(theX, theY, theWidth, theHeight);
		}

		/// <summary>描边矩形（1px 边框）。</summary>
		public static void DrawRect(int theX, int theY, int theWidth, int theHeight, SexyColor theColor)
		{
			Sexy.Graphics g = GlobalStaticVars.g;
			if (g == null)
			{
				return;
			}
			g.SetColor(theColor.Color, false);
			g.DrawRect(theX, theY, theWidth, theHeight);
		}

		/// <summary>绘制一行文本（UI 同款 14px 描线字体）。</summary>
		public static void DrawText(string theText, int theX, int theY, SexyColor theColor, DrawStringJustification theJustification = DrawStringJustification.DS_ALIGN_LEFT, float theScale = 1f)
		{
			Sexy.Graphics g = GlobalStaticVars.g;
			if (g == null || theText == null)
			{
				return;
			}
			GlobalStaticVars.mGlobalContent.SetLocalizeFont(Lawn.Loc_Font.kArial);
			TodCommon.TodDrawString(g, theText, theX, theY, Resources.FONT_CONTINUUMBOLD14OUTLINE, theColor, theJustification, theScale);
		}

		/// <summary>当前屏幕宽（逻辑坐标）。</summary>
		public static int ScreenWidth
		{
			get
			{
				Sexy.SexyAppBase app = Sexy.GlobalStaticVars.gSexyAppBase;
				return app != null ? app.mWidth : 0;
			}
		}

		/// <summary>当前屏幕高（逻辑坐标）。</summary>
		public static int ScreenHeight
		{
			get
			{
				Sexy.SexyAppBase app = Sexy.GlobalStaticVars.gSexyAppBase;
				return app != null ? app.mHeight : 0;
			}
		}
	}
}
