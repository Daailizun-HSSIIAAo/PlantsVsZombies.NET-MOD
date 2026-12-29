// 公开的 MOD 绘制门面。所有方法都可以安全地在 ModEvents.UIDraw 回调
//（或游戏更新）中调用，并且只使用公开的参数类型和返回类型。
using System;
using Microsoft.Xna.Framework;
using Sexy;
using Sexy.TodLib;

namespace Lawn.Modding
{
	/// <summary>面向 MOD UI 的叠加层绘制、MOD 美术、文本与局部变换接口。</summary>
	public static class ModDrawApi
	{
		// 可选的内部快速路径。每条记录描述一条线段 (x1,y1,x2,y2,width)
		// 或一个填充矩形 (x,y,w,h,0)。所有坐标都相对于该字形。
		internal static Action<int, int, SexyColor> CompileLineGlyph(int[] parts)
		{
			if (parts == null || parts.Length == 0 || parts.Length % 5 != 0)
				throw new ArgumentException("Expected groups of five integers.", nameof(parts));
			var shape = new ModRendering.GlyphPart[parts.Length / 5];
			for (int i = 0; i < parts.Length; i += 5)
			{
				int width = parts[i + 4];
				if (width < 0 || (width == 0 && (parts[i + 2] <= 0 || parts[i + 3] <= 0)))
					throw new ArgumentOutOfRangeException(nameof(parts));
				shape[i / 5] = new ModRendering.GlyphPart(parts[i], parts[i + 1], parts[i + 2], parts[i + 3], width);
			}
			return (x, y, color) => ModRendering.DrawGlyph(shape, x, y, color.Color);
		}

		public static void FillRect(int theX, int theY, int theWidth, int theHeight, SexyColor theColor)
		{
			ModRendering.FillRect(theX, theY, theWidth, theHeight, theColor.Color);
		}

		public static void FillRect(int theX, int theY, int theWidth, int theHeight, byte theRed, byte theGreen, byte theBlue, byte theAlpha = 255)
		{
			ModRendering.FillRect(theX, theY, theWidth, theHeight, new SexyColor(theRed, theGreen, theBlue, theAlpha).Color);
		}

		/// <summary>绘制 1 像素宽的空心矩形边框。</summary>
		public static void DrawRect(int theX, int theY, int theWidth, int theHeight, SexyColor theColor)
		{
			DrawOutlineRect(theX, theY, theWidth, theHeight, theColor, 1);
		}

		public static void DrawOutlineRect(int theX, int theY, int theWidth, int theHeight, SexyColor theColor, int theThickness = 1)
		{
			ModRendering.DrawOutlineRect(theX, theY, theWidth, theHeight, theColor.Color, theThickness);
		}

		public static void DrawLine(int theX1, int theY1, int theX2, int theY2, int theWidth, SexyColor theColor)
		{
			ModRendering.DrawThickLine(theX1, theY1, theX2, theY2, Math.Max(1, theWidth), theColor.Color);
		}

		/// <summary>设计文档中 DrawLine 的别名。</summary>
		public static void DrawThickLine(int theX1, int theY1, int theX2, int theY2, int theWidth, SexyColor theColor)
		{
			DrawLine(theX1, theY1, theX2, theY2, theWidth, theColor);
		}

		// ---------------- MOD 自带美术（注册 API 见 ModArtRegistry.RegisterArt） ----------------

		/// <summary>在给定的左上角位置绘制一帧。</summary>
		public static bool DrawImage(string theArtId, int theX, int theY, int theFrameIndex = 0)
		{
			return ModRendering.DrawArt(theArtId, theX, theY, new SexyColor(255, 255, 255, 255), 0f, false, false, theFrameIndex);
		}

		/// <summary>绘制一帧 MOD 自带美术；当美术不存在或仍在加载时返回 false。</summary>
		public static bool DrawImage(string theArtId, int theX, int theY, float theRotation, bool theMirrorX = false, bool theMirrorY = false, int theFrameIndex = 0)
		{
			return ModRendering.DrawArt(theArtId, theX, theY, new SexyColor(255, 255, 255, 255), theRotation, theMirrorX, theMirrorY, theFrameIndex);
		}

		/// <summary>绘制一帧并指定旋转弧度，可选择是否镜像翻转。</summary>
		public static bool DrawImageRotated(string theArtId, int theX, int theY, float theRotationRadians, bool theMirrorX = false, bool theMirrorY = false, int theFrameIndex = 0)
		{
			return ModRendering.DrawArt(theArtId, theX, theY, new SexyColor(255, 255, 255, 255), theRotationRadians, theMirrorX, theMirrorY, theFrameIndex);
		}

		public static bool DrawImageTinted(string theArtId, int theX, int theY, SexyColor theTint, int theFrameIndex = 0)
		{
			return ModRendering.DrawArt(theArtId, theX, theY, theTint, 0f, false, false, theFrameIndex);
		}

		public static bool DrawImageTinted(string theArtId, int theX, int theY, SexyColor theTint, float theRotation, bool theMirrorX = false, bool theMirrorY = false, int theFrameIndex = 0)
		{
			// SexyColor 的 RGBA 构造函数已经生成预乘 alpha 的 RGB。
			return ModRendering.DrawArt(theArtId, theX, theY, theTint, theRotation, theMirrorX, theMirrorY, theFrameIndex);
		}

		public static bool DrawImageStretched(string theArtId, int theX, int theY, int theWidth, int theHeight, int theFrameIndex = 0)
		{
			return ModRendering.DrawArt(theArtId, theX, theY, new SexyColor(255, 255, 255, 255), 0f, false, false, theFrameIndex, theWidth, theHeight, true);
		}
		/// <summary>带颜色/透明度调制的拉伸绘制；适合作为面板、HUD 或弹窗背景图（可做成半透明压暗的贴图底）。</summary>
		public static bool DrawImageStretched(string theArtId, int theX, int theY, int theWidth, int theHeight, SexyColor theTint, int theFrameIndex = 0)
		{
			if (theWidth <= 0 || theHeight <= 0) return false;
			return ModRendering.DrawArt(theArtId, theX, theY, theTint, 0f, false, false, theFrameIndex, theWidth, theHeight, true);
		}

		/// <summary>把游戏内置图集（原版 IMAGE_* 资源，例如 IMAGE_ALMANAC_CLAY_TABLET / IMAGE_ALMANAC_PAPER）拉伸绘制到指定逻辑矩形。仅绘制，不注册新内容；资源不存在时返回 false。</summary>
		public static bool DrawAtlasImageStretched(string theImageId, int theX, int theY, int theWidth, int theHeight)
		{
			return ModRendering.DrawAtlasImageStretched(theImageId, theX, theY, theWidth, theHeight, new SexyColor(255, 255, 255, 255));
		}

		/// <summary>带色调地绘制游戏内置图集图片。</summary>
		public static bool DrawAtlasImageStretched(string theImageId, int theX, int theY, int theWidth, int theHeight, SexyColor theTint)
		{
			return ModRendering.DrawAtlasImageStretched(theImageId, theX, theY, theWidth, theHeight, theTint);
		}

		public static bool DrawImageCentered(string theArtId, int theCenterX, int theCenterY, float theScale = 1f, float theRotation = 0f, SexyColor theTint = default(SexyColor), int theFrameIndex = 0)
		{
			// default(SexyColor) 表示“不调制颜色”；其余显式传入的颜色按原值使用。
			bool untinted = theTint.mRed == 0 && theTint.mGreen == 0 && theTint.mBlue == 0 && theTint.mAlpha == 0;
			ModArtDefinition def;
			if (!ModArtRegistry.TryGetArtById(theArtId, out def)) return false;
			int w, h;
			if (def.FrameWidth > 0) { w = def.FrameWidth; h = def.FrameHeight; }
			else
			{
				Image img = ModArtRegistry.ResolveImage(theArtId, theFrameIndex);
				if (img == null) return false;
				w = img.mWidth; h = img.mHeight;
			}
			PushTransform();
			Translate(theCenterX, theCenterY);
			ModRendering.Rotate(theRotation);
			Scale(theScale, theScale);
			Translate(-w / 2f, -h / 2f);
			// 以零旋转布局该帧，再通过局部变换让它的坐标围绕指定中心旋转。
			// ModRendering.DrawArt 的原生旋转原点固定为 (0,0)。
			bool result = DrawImageTinted(theArtId, 0, 0, untinted ? new SexyColor(255, 255, 255, 255) : theTint, 0f, false, false, theFrameIndex);
			PopTransform();
			return result;
		}

		/// <summary>
		/// 绘制程序化体积雾/烟云团：由非圆形 fBm 噪声与完全透明的软边缘构成，可旋转、非等比拉伸和叠层。
		/// 坐标单位为逻辑像素，中心点定位；theTint 的 alpha 控制浓度（低 alpha 多层叠加可形成沿行飘动的雾带），theVariant 选择 4 种噪声变体。
		/// 仅提交一个纹理四边形，不逐像素分配；颜色使用预乘 alpha，theTint 可直接传 new SexyColor(r,g,b,a)。
		/// </summary>
		public static bool DrawSoftFog(float theCenterX, float theCenterY, float theWidth, float theHeight, float theRotation, SexyColor theTint, int theVariant = 0)
		{
			if (theWidth <= 0f || theHeight <= 0f || theTint.mAlpha == 0) return false;
			return ModRendering.DrawSoftFog(theCenterX, theCenterY, theWidth, theHeight, theRotation, theTint.Color, theVariant);
		}

		// ---------------- 文本 ----------------

		/// <summary>使用默认的本地化字体绘制单行文本。</summary>
		public static void DrawText(string theText, int theX, int theY, SexyColor theColor)
		{
			ModRendering.DrawText(theText, theX, theY, theColor, DrawStringJustification.DS_ALIGN_LEFT, null, 1f);
		}

		/// <summary>使用可选的已注册字体 id 绘制单行文本。</summary>
		public static void DrawText(string theText, int theX, int theY, SexyColor theColor, DrawStringJustification theJustification = DrawStringJustification.DS_ALIGN_LEFT, string theFontId = null)
		{
			ModRendering.DrawText(theText, theX, theY, theColor, theJustification, theFontId, 1f);
		}

		/// <summary>使用显式缩放比例和可选的已注册字体 id 绘制单行文本。</summary>
		public static void DrawText(string theText, int theX, int theY, SexyColor theColor, DrawStringJustification theJustification, float theScale, string theFontId = null)
		{
			ModRendering.DrawText(theText, theX, theY, theColor, theJustification, theFontId, theScale);
		}

		public static void DrawTextOutlined(string theText, int theX, int theY, SexyColor theColor, DrawStringJustification theJustification = DrawStringJustification.DS_ALIGN_LEFT, string theFontId = null)
		{
			ModRendering.DrawTextOutlined(theText, theX, theY, theColor, theJustification, theFontId);
		}

		public static void DrawTextShadow(string theText, int theX, int theY, SexyColor theColor, DrawStringJustification theJustification = DrawStringJustification.DS_ALIGN_LEFT, string theFontId = null)
		{
			ModRendering.DrawText(theText, theX + 1, theY + 1, new SexyColor(0, 0, 0, 160), theJustification, theFontId, 1f);
			ModRendering.DrawText(theText, theX, theY, theColor, theJustification, theFontId, 1f);
		}

		public static int MeasureTextWidth(string theText, string theFontId = null)
		{
			return ModRendering.MeasureTextWidth(theText, theFontId);
		}

		public static int MeasureTextHeight(string theFontId = null)
		{
			return ModRendering.MeasureTextHeight(theFontId);
		}

		/// <summary>可传给各重载 theFontId 参数的字体 id：包含原版内置字体以及已注册的 MOD 自定义字体。</summary>
		public static string[] GetRegisteredFontIds()
		{
			return ModRendering.GetRegisteredFontIds();
		}

		// ---------------- 状态（每帧重置） ----------------

		/// <summary>为后续门面图元切换加色混合。每帧自动重置。</summary>
		public static void SetAdditiveBlend(bool theEnabled)
		{
			ModRendering.SetAdditiveBlend(theEnabled);
		}

		/// <summary>将后续门面图元裁剪到逻辑坐标矩形内。每帧自动清除。</summary>
		public static void SetClipRect(int theX, int theY, int theWidth, int theHeight)
		{
			ModRendering.SetClipRect(theX, theY, theWidth, theHeight);
		}

		public static void ClearClipRect()
		{
			ModRendering.ClearClipRect();
		}

		public static void PushTransform()
		{
			ModRendering.PushTransform();
		}

		public static void PopTransform()
		{
			ModRendering.PopTransform();
		}

		public static void Translate(int theDeltaX, int theDeltaY)
		{
			ModRendering.Translate(theDeltaX, theDeltaY);
		}

		public static void Translate(float theDeltaX, float theDeltaY)
		{
			ModRendering.Translate(theDeltaX, theDeltaY);
		}

		public static void TranslateTransform(float theDeltaX, float theDeltaY)
		{
			ModRendering.Translate(theDeltaX, theDeltaY);
		}

		public static void Scale(float theScaleX, float theScaleY)
		{
			ModRendering.Scale(theScaleX, theScaleY);
		}

		public static void ScaleTransform(float theScaleX, float theScaleY)
		{
			ModRendering.Scale(theScaleX, theScaleY);
		}

		/// <summary>便捷方法：以指定颜色绘制 1x1 逻辑像素矩形（与 FillRect 使用同一套状态）。</summary>
		public static void DrawPixel(int theX, int theY, SexyColor theColor)
		{
			ModRendering.FillRect(theX, theY, 1, 1, theColor.Color);
		}

		public static int ScreenWidth
		{
			get
			{
				Sexy.SexyAppBase app = Sexy.GlobalStaticVars.gSexyAppBase;
				return app != null ? app.mWidth : 0;
			}
		}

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
