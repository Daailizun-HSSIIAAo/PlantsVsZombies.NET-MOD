// Public MOD drawing facade. All methods are safe to call from a ModEvents.UIDraw
// callback (or a game update) and use only public parameter/return types.
using System;
using Microsoft.Xna.Framework;
using Sexy;
using Sexy.TodLib;

namespace Lawn.Modding
{
	/// <summary>Overlay drawing, MOD art, text and local transforms for MOD UI.</summary>
	public static class ModDrawApi
	{
		// Optional internal fast path. Each record describes a line (x1,y1,x2,y2,width)
		// or a filled rectangle (x,y,w,h,0). All coordinates are local to the glyph.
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

		/// <summary>1px outline rectangle.</summary>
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

		/// <summary>Design-document alias for DrawLine.</summary>
		public static void DrawThickLine(int theX1, int theY1, int theX2, int theY2, int theWidth, SexyColor theColor)
		{
			DrawLine(theX1, theY1, theX2, theY2, theWidth, theColor);
		}

		// ---------------- owned art (see ModLoader API RegisterArt) ----------------

		/// <summary>Draws one frame at the given top-left position.</summary>
		public static bool DrawImage(string theArtId, int theX, int theY, int theFrameIndex = 0)
		{
			return ModRendering.DrawArt(theArtId, theX, theY, new SexyColor(255, 255, 255, 255), 0f, false, false, theFrameIndex);
		}

		/// <summary>Draws a MOD-owned art frame. Returns false when the art is missing or still loading.</summary>
		public static bool DrawImage(string theArtId, int theX, int theY, float theRotation, bool theMirrorX = false, bool theMirrorY = false, int theFrameIndex = 0)
		{
			return ModRendering.DrawArt(theArtId, theX, theY, new SexyColor(255, 255, 255, 255), theRotation, theMirrorX, theMirrorY, theFrameIndex);
		}

		/// <summary>Draws one frame with rotation in radians and optional mirroring.</summary>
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
			// SexyColor's RGBA constructor already produces premultiplied RGB.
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
			// The default(SexyColor) value means "no tint"; any explicitly supplied color is used as-is.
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
			// Lay out the frame with identity rotation and rotate its local coordinates around
			// the requested centre. ModRendering.DrawArt's native rotation origin is (0,0).
			bool result = DrawImageTinted(theArtId, 0, 0, untinted ? new SexyColor(255, 255, 255, 255) : theTint, 0f, false, false, theFrameIndex);
			PopTransform();
			return result;
		}

		// ---------------- text ----------------

		/// <summary>Draws one line using the default localized font.</summary>
		public static void DrawText(string theText, int theX, int theY, SexyColor theColor)
		{
			ModRendering.DrawText(theText, theX, theY, theColor, DrawStringJustification.DS_ALIGN_LEFT, null, 1f);
		}

		/// <summary>Draws one line with an optional registered font id.</summary>
		public static void DrawText(string theText, int theX, int theY, SexyColor theColor, DrawStringJustification theJustification = DrawStringJustification.DS_ALIGN_LEFT, string theFontId = null)
		{
			ModRendering.DrawText(theText, theX, theY, theColor, theJustification, theFontId, 1f);
		}

		/// <summary>Draws one line with explicit scale and an optional registered font id.</summary>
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

		/// <summary>Fonts that can be passed to the theFontId overloads (vanilla registered ids).</summary>
		public static string[] GetRegisteredFontIds()
		{
			return ModRendering.GetRegisteredFontIds();
		}

		// ---------------- state (reset every frame) ----------------

		/// <summary>Toggle additive blending for subsequent facade primitives. Reset automatically each frame.</summary>
		public static void SetAdditiveBlend(bool theEnabled)
		{
			ModRendering.SetAdditiveBlend(theEnabled);
		}

		/// <summary>Clip subsequent facade primitives to a logical-coordinate rectangle. Cleared each frame.</summary>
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

		/// <summary>Convenience: a 1x1 logical pixel rectangle in the given color (uses the same state as FillRect).</summary>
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
