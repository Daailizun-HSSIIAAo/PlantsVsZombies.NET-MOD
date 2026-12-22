using System;
using System.Collections.Generic;
using System.Text;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Sexy
{
	
	internal class Font
	{
		public int FontId { get; private set; }

		public Vector2 scale
		{
			get
			{
				return new Vector2(this.mScaleX * FrameworkConstants.Font_Scale, this.mScaleY * FrameworkConstants.Font_Scale);
			}
		}

		/// <summary>true 表示该字体当前由资源包替换渲染器（字段级 TTF/XNB 或本地化字体资源包）提供，度量应按实际字形而非原版固定字宽估算。</summary>
		internal bool UsesReplacementRenderer
		{
			get
			{
				if (this.mModRenderer != null) return true;
				try { return Font.GetPackLocalizedRenderer() != null; }
				catch { return false; }
			}
		}

		public int mHeight
		{
			get
			{
				return (int)((float)this.height * this.mScaleY * FrameworkConstants.Font_Scale);
			}
			set
			{
				this.height = value;
			}
		}

		
		public void AddCharacterOffset(char c, Vector2 offset)
		{
			this.mCharOffsets.Add(c, offset);
		}

		
		static Font()
		{
			for (int i = 0; i < 40; i++)
			{
				Font.charDictionaries.Push(new Dictionary<char, int>(100));
			}
			for (int j = 0; j < 40; j++)
			{
				Font.stringDictionaries.Push(new Dictionary<string, int>(100));
			}
		}

		
		private static Dictionary<char, int> GetNewCharDictionary()
		{
			if (Font.charDictionaries.Count > 0)
			{
				return Font.charDictionaries.Pop();
			}
			return new Dictionary<char, int>(100);
		}

		
		private static Dictionary<string, int> GetNewStringDictionary()
		{
			if (Font.stringDictionaries.Count > 0)
			{
				return Font.stringDictionaries.Pop();
			}
			return new Dictionary<string, int>(100);
		}

		
		public Font.CachedStringInfo GetWordWrappedSubStrings(string theLine, TRect theRect)
		{
			Dictionary<string, Font.CachedStringInfo> dictionary;
			if (!Font.allCachedStringWidths.TryGetValue(theRect, out dictionary))
			{
				dictionary = new Dictionary<string, Font.CachedStringInfo>(10);
				Font.allCachedStringWidths.Add(theRect, dictionary);
			}
			Font.CachedStringInfo cachedStringInfo;
			if (!dictionary.TryGetValue(theLine, out cachedStringInfo))
			{
				int num = 0;
				int num2 = 0;
				int num3 = 0;
				int num4 = 0;
				List<StringBuilder> list = new List<StringBuilder>();
				list.Add(new StringBuilder());
				for (int i = 0; i < theLine.Length; i++)
				{
					if (char.IsWhiteSpace(theLine[i]))
					{
						int num5 = this.StringWidth(theLine.Substring(num2, i - num2));
						if (num5 < theRect.mWidth)
						{
							list[list.Count - 1].Append(theLine, num, i - num);
							num = (num3 = i);
							num4 = num5;
						}
						else
						{
							list.Add(new StringBuilder());
							list[list.Count - 1].Append(theLine, num, i - num);
							num2 = num;
							num4 = this.StringWidth(theLine.Substring(num, i - num));
							num = (num3 = i);
						}
					}
				}
				if (num4 + this.StringWidth(theLine.Substring(num3, theLine.Length - num3)) > theRect.mWidth && list[list.Count - 1].Length > 0)
				{
					list.Add(new StringBuilder());
				}
				list[list.Count - 1].Append(theLine, num3, theLine.Length - num3);
				string[] array = new string[list.Count];
				for (int j = 0; j < list.Count; j++)
				{
					array[j] = list[j].ToString().Trim();
				}
				cachedStringInfo = new Font.CachedStringInfo(array, this);
				dictionary.Add(theLine, cachedStringInfo);
			}
			return cachedStringInfo;
		}

		
		public int LayerCount
		{
			get
			{
				return this.mFonts.Count;
			}
		}

		
		public Font()
		{
			this.FontId = Font.nextId++;
			this.drawStringBuilder.Append("A");
			this.mAscent = 0;
			this.mHeight = 0;
			this.mAscentPadding = 0;
			this.mLineSpacingOffset = 0;
			this.mFonts = new List<SpriteFont>();
			this.mOffsets = new List<Vector2>();
		}

		
		public Font(Font theFont)
		{
			this.FontId = Font.nextId++;
			this.drawStringBuilder.Append("A");
			this.mAscent = theFont.mAscent;
			this.mHeight = theFont.mHeight;
			this.mAscentPadding = theFont.mAscentPadding;
			this.mLineSpacingOffset = theFont.mLineSpacingOffset;
			this.mFonts = new List<SpriteFont>();
			for (int i = 0; i < theFont.mFonts.Count; i++)
			{
				this.mFonts.Add(theFont.mFonts[i]);
			}
			this.mOffsets = new List<Vector2>();
			for (int j = 0; j < theFont.mOffsets.Count; j++)
			{
				this.mOffsets.Add(theFont.mOffsets[j]);
			}
		}

		
		public static int FontComparer(Font a, Font b)
		{
			if (a == null && b == null)
			{
				return 0;
			}
			if (a == null)
			{
				return 1;
			}
			if (b == null)
			{
				return -1;
			}
			return a.FontId.CompareTo(b.FontId);
		}

		
		public SpriteFont GetFontLayer(int i)
		{
			return this.mFonts[i];
		}

		
		public void AddLayer(SpriteFont font)
		{
			this.AddLayer(font, Vector2.Zero);
		}

		
		public void AddLayer(SpriteFont font, Vector2 offset)
		{
			this.mFonts.Add(font);
			this.mOffsets.Add(offset);
			this.enabledLayers.Add(true);
		}

		
		public void EnableLayer(int layer, bool enabled)
		{
			this.enabledLayers[layer] = enabled;
		}

		
		public void Dispose()
		{
		}

		
		public int GetAscent()
		{
			return (int)((float)this.mAscent * this.scale.Y);
		}

		
		public int GetAscentPadding()
		{
			return this.mAscentPadding;
		}

		
		public int GetDescent()
		{
			int num = this.GetHeight();
			return num + this.mAscent;
		}

		
		public int GetHeight()
		{
			if (this.mModRenderer != null) return (int)Math.Ceiling((double)this.mModRenderer.GetLineHeight(this.mScaleY * FrameworkConstants.Font_Scale));
			return this.StringHeight("1");
		}

		
		public int GetLineSpacingOffset()
		{
			return this.mLineSpacingOffset;
		}

		
		public int GetLineSpacing()
		{
			if (this.mModRenderer != null) return (int)Math.Ceiling((double)this.mModRenderer.GetLineHeight(this.mScaleY * FrameworkConstants.Font_Scale));
			IModFontRenderer packLocalized = this.mSuppressPackLocalized ? null : Font.GetPackLocalizedRenderer();
			if (packLocalized != null) return (int)Math.Ceiling((double)packLocalized.GetLineHeight(this.mScaleY * FrameworkConstants.Font_Scale));
			int num = 0;
			for (int i = 0; i < this.mFonts.Count; i++)
			{
				if (this.mFonts[i].LineSpacing > num)
				{
					num = this.mFonts[i].LineSpacing;
				}
			}
			return (int)((float)num * this.scale.Y);
		}

		
		public int StringWidth(string theString)
		{
			if (this.mModRenderer != null)
			{
				if (string.IsNullOrEmpty(theString)) return 0;
				return (int)Math.Ceiling((double)this.mModRenderer.MeasureString(theString, this.mScaleX * FrameworkConstants.Font_Scale, this.mScaleY * FrameworkConstants.Font_Scale).X);
			}
			IModFontRenderer packLocalized = this.mSuppressPackLocalized ? null : Font.GetPackLocalizedRenderer();
			if (packLocalized != null)
			{
				if (string.IsNullOrEmpty(theString)) return 0;
				return (int)Math.Ceiling((double)packLocalized.MeasureString(theString, this.mScaleX * FrameworkConstants.Font_Scale, this.mScaleY * FrameworkConstants.Font_Scale).X);
			}
			if (this.StringWidthCachingEnabled)
			{
				Dictionary<string, int> dictionary = null;
				if (this.StringWidthCachingEnabled && !this.cachedStringWidths.TryGetValue(this.mScaleX, out dictionary))
				{
					dictionary = Font.GetNewStringDictionary();
					this.cachedStringWidths.Add(this.mScaleX, dictionary);
				}
				int num;
				if (!dictionary.TryGetValue(theString, out num))
				{
					num = this.ComputeStringWidthForCache(theString);
					dictionary.Add(theString, num);
				}
			}
			else
			{
				int num = this.ComputeStringWidthForCache(theString);
			}
			return theString.Length * GlobalStaticVars.mGlobalContent.GetLocalizedFontSize();
		}

		
		private int ComputeStringWidthForCache(string theString)
		{
			float num = 0f;
			for (int i = 0; i < this.mFonts.Count; i++)
			{
				float num2 = this.mOffsets[i].X * this.mScaleX * FrameworkConstants.Font_Scale;
				for (int j = 0; j < theString.Length; j++)
				{
					if (char.IsWhiteSpace(theString[j]))
					{
						num2 += (float)this.StringWidth(this.SpaceChar);
					}
					else
					{
						this.drawStringBuilder[0] = theString[j];
						num2 += (float)(this.StringWidth(this.drawStringBuilder) - this.characterOffsetMagic);
					}
				}
				if (num2 > num)
				{
					num = num2;
				}
			}
			return (int)num;
		}

		
		public int StringWidth(StringBuilder theString)
		{
			if (this.mModRenderer != null)
			{
				if (theString == null || theString.Length == 0) return 0;
				return (int)Math.Ceiling((double)this.mModRenderer.MeasureString(theString.ToString(), this.mScaleX * FrameworkConstants.Font_Scale, this.mScaleY * FrameworkConstants.Font_Scale).X);
			}
			int result = 0;
			if (theString.Length == 0)
			{
				return result;
			}
			return this.ComputeStringWidthForCache(theString);
		}

		
		private int ComputeStringWidthForCache(StringBuilder theString)
		{
			int num = int.MaxValue;
			for (int i = 0; i < this.mFonts.Count; i++)
			{
				int num2 = 0;
				if (theString.Length <= 1)
				{
					if (char.IsWhiteSpace(theString[0]))
					{
						num2 += this.StringWidth(this.SpaceChar);
					}
					else if (this.mCharOffsets.ContainsKey(theString[0]))
					{
						num2 += (int)(this.mFonts[i].MeasureString(theString).X * this.mScaleX * FrameworkConstants.Font_Scale);
					}
				}
				else
				{
					for (int j = 0; j < theString.Length; j++)
					{
						this.drawStringBuilder[0] = theString[j];
						num2 += this.StringWidth(this.drawStringBuilder);
					}
				}
				if (num2 < num)
				{
					num = num2;
				}
			}
			return num - this.characterOffsetMagic * theString.Length;
		}

		
		public int StringHeight(string theString)
		{
			if (this.mModRenderer != null)
			{
				if (string.IsNullOrEmpty(theString)) return (int)Math.Ceiling((double)this.mModRenderer.GetLineHeight(this.mScaleY * FrameworkConstants.Font_Scale));
				return (int)Math.Ceiling((double)this.mModRenderer.MeasureString(theString, this.mScaleX * FrameworkConstants.Font_Scale, this.mScaleY * FrameworkConstants.Font_Scale).Y);
			}
			IModFontRenderer packLocalized = this.mSuppressPackLocalized ? null : Font.GetPackLocalizedRenderer();
			if (packLocalized != null)
			{
				if (string.IsNullOrEmpty(theString)) return (int)Math.Ceiling((double)packLocalized.GetLineHeight(this.mScaleY * FrameworkConstants.Font_Scale));
				return (int)Math.Ceiling((double)packLocalized.MeasureString(theString, this.mScaleX * FrameworkConstants.Font_Scale, this.mScaleY * FrameworkConstants.Font_Scale).Y);
			}
			int num = 0;
			for (int i = 0; i < this.mFonts.Count; i++)
			{
				for (int j = 0; j < theString.Length; j++)
				{
					if (char.IsWhiteSpace(theString[j]))
					{
						this.drawStringBuilder[0] = this.SpaceChar[0];
					}
					else
					{
						this.drawStringBuilder[0] = theString[j];
					}
					int num2 = 0;
					if (this.mCharOffsets.ContainsKey(this.drawStringBuilder[0]))
					{
						num2 = (int)this.mFonts[i].MeasureString(this.drawStringBuilder).Y;
					}
					if (num2 > num)
					{
						num = num2;
					}
				}
			}
			return (int)((float)num * this.scale.Y);
		}

		
		public Vector2 MeasureString(string theString)
		{
			return new Vector2((float)this.StringWidth(theString), (float)this.StringHeight(theString));
		}

		
		public int CharWidth(char theChar)
		{
			this.drawStringBuilder[0] = theChar;
			return this.StringWidth(this.drawStringBuilder);
		}

		
		public int CharWidthKern(char theChar, char thePrevChar)
		{
			return GlobalStaticVars.mGlobalContent.GetLocalizedFontSize();
		}

		
		public void DrawStringLayer(Graphics g, int theX, int theY, string theString, Color theColor, int layer)
		{
			if (this.mModRenderer != null)
			{
				if (layer < 0 || layer >= this.mOffsets.Count || !this.enabledLayers[layer]) return;
				// 资源包 TTF/XNB 字形按固定像素尺寸栅格化；只应用字体自身缩放与统一 Font_Scale，
				// 不继承 Graphics 的设备变换缩放，避免原生弹窗/切换资源组时随 g.mScale 变小。
				float sx = this.mScaleX * FrameworkConstants.Font_Scale;
				float sy = this.mScaleY * FrameworkConstants.Font_Scale;
				Vector2 offset = this.mOffsets[layer] * sx;
				this.mModRenderer.DrawString(g, theX + (int)offset.X, theY + (int)offset.Y, theString, theColor, sx, sy);
				return;
			}
			if (!this.enabledLayers[layer])
			{
				return;
			}
			Vector2 value = new Vector2((float)theX, (float)theY);
			Vector2 value2 = value + this.mOffsets[layer] * (this.mScaleX * this.mGraphicsScaleX) * FrameworkConstants.Font_Scale;
			if (!string.IsNullOrEmpty(theString) && this.mCharOffsets.ContainsKey(theString[0]))
			{
				value2.X -= this.mCharOffsets[theString[0]].X * (this.mScaleX * this.mGraphicsScaleX) * FrameworkConstants.Font_Scale;
			}
			for (int i = 0; i < theString.Length; i++)
			{
				if (char.IsWhiteSpace(theString[i]))
				{
					value2.X += (float)this.StringWidth(this.SpaceChar);
				}
				else
				{
					this.drawStringBuilder[0] = theString[i];
					if (this.mCharOffsets.ContainsKey(theString[i]))
					{
						Vector2 position = value2 + this.mCharOffsets[theString[i]] * (this.mScaleX * this.mGraphicsScaleX) * FrameworkConstants.Font_Scale;
						Graphics.spriteBatch.DrawString(this.mFonts[layer], this.drawStringBuilder, position, theColor, 0f, Vector2.Zero, this.scale, SpriteEffects.None, 1f - (float)layer / (float)this.mFonts.Count);
						value2.X += (float)(this.StringWidth(this.drawStringBuilder) - this.characterOffsetMagic);
					}
				}
			}
		}

		
		public void DrawString(Graphics g, int theX, int theY, string theString, Color theColor)
		{
			if (string.IsNullOrEmpty(theString))
			{
				return;
			}
			if (this.mModRenderer != null)
			{
				this.mModRenderer.DrawString(g, theX, theY, theString, theColor, this.mScaleX * FrameworkConstants.Font_Scale, this.mScaleY * FrameworkConstants.Font_Scale);
				return;
			}
			IModFontRenderer packLocalized = Font.GetPackLocalizedRenderer();
			if (packLocalized != null)
			{
				packLocalized.DrawString(g, theX, theY, theString, theColor, this.mScaleX * FrameworkConstants.Font_Scale, this.mScaleY * FrameworkConstants.Font_Scale);
				return;
			}
			g.EndDrawImageTransformed();
			SpriteFont font = GlobalStaticVars.mGlobalContent.GetLocalizedFont();
			SpriteFont fallbackFont = GlobalStaticVars.mGlobalContent.GetLocalizedFallbackFont();
			bool useFallback = false;
			if (fallbackFont != null)
			{
				for (int i = 0; i < theString.Length; i++)
				{
					if (!font.Characters.Contains(theString[i]) && fallbackFont.Characters.Contains(theString[i]))
					{
						useFallback = true;
						break;
					}
				}
			}
			if (useFallback)
			{
				g.HardwareClip();
				this.DrawStringWithFallback(font, fallbackFont, theX, theY, theString, theColor);
				g.EndHardwareClip();
				return;
			}
			StringBuilder theSB = new StringBuilder(theString);
			for (int i = 0; i < theString.Length; i++)
			{
				if (!font.Characters.Contains(theString[i]))
				{   // invalid character to render
					theSB[i] = '口';
				}
			}
				g.HardwareClip();
			Graphics.spriteBatch.DrawString(font, theSB, new Vector2((float)theX, (float)theY), theColor, 0f, new Vector2(0f, 0f), GlobalStaticVars.mGlobalContent.GetLocalizedFontScale(), SpriteEffects.None, 0f);
				g.EndHardwareClip();
		}

		/// <summary>
		/// Draws into an already-open SpriteBatch (the batch already carries the MOD scissor/matrix).
		/// The caller's font scale fields are restored after the call.
		/// </summary>
		internal void DrawStringToBatch(SpriteBatch batch, int theX, int theY, string theString, Color theColor, float theScale)
		{
			if (batch == null || string.IsNullOrEmpty(theString) || theColor.A == 0) return;
			float oldSx = this.mScaleX, oldSy = this.mScaleY;
			float oldGx = this.mGraphicsScaleX, oldGy = this.mGraphicsScaleY;
			this.mGraphicsScaleX = 1f;
			this.mGraphicsScaleY = 1f;
			this.mScaleX = theScale;
			this.mScaleY = theScale;
			try
			{
				if (this.mModRenderer != null)
				{
					this.mModRenderer.DrawString(batch, theX, theY, theString, theColor, this.mScaleX * FrameworkConstants.Font_Scale, this.mScaleY * FrameworkConstants.Font_Scale);
					return;
				}
				IModFontRenderer packLocalized = this.mSuppressPackLocalized ? null : Font.GetPackLocalizedRenderer();
				if (packLocalized != null)
				{
					packLocalized.DrawString(batch, theX, theY, theString, theColor, this.mScaleX * FrameworkConstants.Font_Scale, this.mScaleY * FrameworkConstants.Font_Scale);
					return;
				}
				SpriteFont font = GlobalStaticVars.mGlobalContent.GetLocalizedFont();
				SpriteFont fallbackFont = GlobalStaticVars.mGlobalContent.GetLocalizedFallbackFont();
				bool useFallback = false;
				if (fallbackFont != null)
				{
					for (int i = 0; i < theString.Length; i++)
					{
						if (!font.Characters.Contains(theString[i]) && fallbackFont.Characters.Contains(theString[i]))
						{
							useFallback = true;
							break;
						}
					}
				}
				if (useFallback)
				{
					this.DrawStringWithFallbackToBatch(batch, font, fallbackFont, theX, theY, theString, theColor);
					return;
				}
				bool hasMissing = false;
				for (int i = 0; i < theString.Length; i++)
				{
					if (!font.Characters.Contains(theString[i])) { hasMissing = true; break; }
				}
				if (!hasMissing)
				{
					batch.DrawString(font, theString, new Vector2((float)theX, (float)theY), theColor, 0f, Vector2.Zero,
						GlobalStaticVars.mGlobalContent.GetLocalizedFontScale(), SpriteEffects.None, 0f);
				}
				else
				{
					StringBuilder theSB = new StringBuilder(theString);
					for (int i = 0; i < theString.Length; i++)
					{
						if (!font.Characters.Contains(theString[i])) theSB[i] = '口';
					}
					batch.DrawString(font, theSB, new Vector2((float)theX, (float)theY), theColor, 0f, Vector2.Zero,
						GlobalStaticVars.mGlobalContent.GetLocalizedFontScale(), SpriteEffects.None, 0f);
				}
			}
			finally
			{
				this.mGraphicsScaleX = oldGx;
				this.mGraphicsScaleY = oldGy;
				this.mScaleX = oldSx;
				this.mScaleY = oldSy;
			}
		}

		private void DrawStringWithFallbackToBatch(SpriteBatch batch, SpriteFont theFont, SpriteFont theFallbackFont, int theX, int theY, string theString, Color theColor)
		{
			float scale = GlobalStaticVars.mGlobalContent.GetLocalizedFontScale();
			float penX = theX;
			float penY = theY;
			int i = 0;
			while (i < theString.Length)
			{
				char c = theString[i];
				if (theFont.Characters.Contains(c))
				{
					int runStart = i;
					while (i < theString.Length && theFont.Characters.Contains(theString[i])) i++;
					string run = theString.Substring(runStart, i - runStart);
					batch.DrawString(theFont, run, new Vector2(penX, penY), theColor, 0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
					penX += theFont.MeasureString(run).X * scale;
				}
				else if (theFallbackFont.Characters.Contains(c))
				{
					string glyph = c.ToString();
					batch.DrawString(theFallbackFont, glyph, new Vector2(penX, penY + FallbackBaselineOffset * scale), theColor, 0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
					penX += theFallbackFont.MeasureString(glyph).X * scale;
					i++;
				}
				else
				{
					string placeholder = theFont.Characters.Contains('口') ? "口" : string.Empty;
					if (placeholder.Length > 0)
					{
						batch.DrawString(theFont, placeholder, new Vector2(penX, penY), theColor, 0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
						penX += theFont.MeasureString(placeholder).X * scale;
					}
					i++;
				}
			}
		}

		// 扩展字库与原版 Yahei 字库由同一字体、同一像素大小生成，但行高/裁剪顶部略有差异；
		// 回退字符稍微上移以与主字库基线对齐。
		private const float FallbackBaselineOffset = -4f;

		/// <summary>主字库缺失的字符改用扩展字库（YaheiExt）逐段绘制，字形、缩放、颜色与原版保持一致。</summary>
		private void DrawStringWithFallback(SpriteFont theFont, SpriteFont theFallbackFont, int theX, int theY, string theString, Color theColor)
		{
			float scale = GlobalStaticVars.mGlobalContent.GetLocalizedFontScale();
			float penX = theX;
			float penY = theY;
			int i = 0;
			while (i < theString.Length)
			{
				char c = theString[i];
				if (theFont.Characters.Contains(c))
				{
					int runStart = i;
					while (i < theString.Length && theFont.Characters.Contains(theString[i]))
					{
						i++;
					}
					string run = theString.Substring(runStart, i - runStart);
					Graphics.spriteBatch.DrawString(theFont, run, new Vector2(penX, penY), theColor, 0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
					penX += theFont.MeasureString(run).X * scale;
				}
				else if (theFallbackFont.Characters.Contains(c))
				{
					string glyph = c.ToString();
					Graphics.spriteBatch.DrawString(theFallbackFont, glyph, new Vector2(penX, penY + FallbackBaselineOffset * scale), theColor, 0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
					penX += theFallbackFont.MeasureString(glyph).X * scale;
					i++;
				}
				else
				{
					// 两个字体都没有该字符时保持旧的占位行为。
					string placeholder = theFont.Characters.Contains('口') ? "口" : string.Empty;
					if (placeholder.Length > 0)
					{
						Graphics.spriteBatch.DrawString(theFont, placeholder, new Vector2(penX, penY), theColor, 0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
						penX += theFont.MeasureString(placeholder).X * scale;
					}
					i++;
				}
			}
		}

        //public void DrawString(Graphics g, int theX, int theY, StringBuilder theString, Color theColor)
        //{
        //	DrawString(g, theX, theY, theString.ToString(), theColor);
        //}

        public void DrawString(Graphics g, int theX, int theY, StringBuilder theString, Color theColor)
        {
            if (theString.Length == 0)
            {
                return;
            }
            if (this.mModRenderer != null)
            {
                this.mModRenderer.DrawString(g, theX, theY, theString.ToString(), theColor, this.mScaleX * FrameworkConstants.Font_Scale, this.mScaleY * FrameworkConstants.Font_Scale);
                return;
            }
            IModFontRenderer packLocalized = Font.GetPackLocalizedRenderer();
            if (packLocalized != null)
            {
                packLocalized.DrawString(g, theX, theY, theString.ToString(), theColor, this.mScaleX * FrameworkConstants.Font_Scale, this.mScaleY * FrameworkConstants.Font_Scale);
                return;
            }
            g.EndDrawImageTransformed();
            Vector2 value = new Vector2((float)theX, (float)theY);
            for (int i = 0; i < this.mFonts.Count; i++)
            {
                if (this.enabledLayers[i])
                {
                    Vector2 vector = value + this.mOffsets[i] * (this.mScaleX * this.mGraphicsScaleX) * FrameworkConstants.Font_Scale;
                    SpriteFont localizedFont = GlobalStaticVars.mGlobalContent.GetLocalizedFont();
                    SpriteFont fallbackFont = GlobalStaticVars.mGlobalContent.GetLocalizedFallbackFont();
                    float localizedFontScale = GlobalStaticVars.mGlobalContent.GetLocalizedFontScale();
                    int localizedFontSize = GlobalStaticVars.mGlobalContent.GetLocalizedFontSize();
                    for (int j = 0; j < theString.Length; j++)
                    {
                        if (char.IsWhiteSpace(theString[j]))
                        {
                            vector.X += (float)this.StringWidth(this.SpaceChar);
                        }
                        else
                        {
                            this.drawStringBuilder[0] = theString[j];
                            char c = theString[j];
                            if (localizedFont.Characters.Contains(c))
                            {
                                Vector2 position = vector + new Vector2((float)localizedFontSize, (float)localizedFontSize) * (this.mScaleX * this.mGraphicsScaleX) * FrameworkConstants.Font_Scale;
                                bool flag = false;
                                char c2 = ' ';
                                if (this.drawStringBuilder.ToString().length() > 0)
                                {
                                    c2 = this.drawStringBuilder.ToString()[0];
                                    if (c2 == '1' || c2 == '2' || c2 == '3' || c2 == '4' || c2 == '5' || c2 == '6' || c2 == '7' || c2 == '8' || c2 == '9' || c2 == '0' || c2 == ',')
                                    {
                                        position.X += 4f;
                                        position.Y += -3f;
                                        flag = true;
                                    }
                                }
                                Graphics.spriteBatch.DrawString(GlobalStaticVars.mGlobalContent.GetLocalizedFont(), this.drawStringBuilder, position, theColor, 0f, new Vector2(0f, 0f), GlobalStaticVars.mGlobalContent.GetLocalizedFontScale(), SpriteEffects.None, 0f);
                                vector.X += (float)(localizedFontSize - this.characterOffsetMagic);
                                if (flag)
                                {
                                    vector.X -= 2f;
                                    if (c2 == ',')
                                    {
                                        vector.X -= 5f;
                                    }
                                }
                            }
                            else if (fallbackFont != null && fallbackFont.Characters.Contains(c))
                            {
                                Vector2 position = vector + new Vector2((float)localizedFontSize, (float)localizedFontSize) * (this.mScaleX * this.mGraphicsScaleX) * FrameworkConstants.Font_Scale;
                                position.Y += FallbackBaselineOffset * localizedFontScale;
                                Graphics.spriteBatch.DrawString(fallbackFont, this.drawStringBuilder, position, theColor, 0f, Vector2.Zero, localizedFontScale, SpriteEffects.None, 0f);
                                vector.X += (float)(localizedFontSize - this.characterOffsetMagic);
                            }
                            else
                            {
                                Vector2 position = vector;
                            }
                        }
                    }
                }
            }
        }


        internal Font Duplicate()
		{
			return this;
		}

		
		public int mAscent;

		
		public int mAscentPadding;

		
		public int characterOffsetMagic;

		
		private int height;

		
		// mScaleX/Y 是字体自身的持久缩放；Graphics.SetFont/SetScale 只写下面的设备级缩放，绝不回写共享字体实例。
		internal float mGraphicsScaleX = 1f;
		internal float mGraphicsScaleY = 1f;
		/// <summary>仅供资源包临时测量绑定替换 renderer 之前的原版字体度量；此时忽略全局本地化替换 renderer。</summary>
		internal bool mSuppressPackLocalized;

		public float mScaleX = 1f;

		
		public float mScaleY = 1f;

		
		private static int nextId;

		
		private List<bool> enabledLayers = new List<bool>();

		
		public int mLineSpacingOffset;

		
		private List<SpriteFont> mFonts;

		
		private List<Vector2> mOffsets;

		
		private Dictionary<char, Vector2> mCharOffsets = new Dictionary<char, Vector2>();

		internal IModFontRenderer mModRenderer;

		private static IModFontRenderer GetPackLocalizedRenderer()
		{
			try
			{
				if (GlobalStaticVars.mGlobalContent == null) return null;
				IModFontRenderer renderer;
				return Lawn.ResourcePacks.ResourcePackManager.TryGetLocalizedFontRenderer((int)GlobalStaticVars.mGlobalContent.GetLocalizeFontId(), out renderer) ? renderer : null;
			}
			catch { return null; }
		}

		
		public string SpaceChar = "k";

		
		private StringBuilder drawStringBuilder = new StringBuilder();

		
		public bool StringWidthCachingEnabled = true;

		
		private static Dictionary<TRect, Dictionary<string, Font.CachedStringInfo>> allCachedStringWidths = new Dictionary<TRect, Dictionary<string, Font.CachedStringInfo>>(20);

		
		private static Stack<Dictionary<char, int>> charDictionaries = new Stack<Dictionary<char, int>>(20);

		
		private static Stack<Dictionary<string, int>> stringDictionaries = new Stack<Dictionary<string, int>>(20);

		
		private Dictionary<float, Dictionary<string, int>> cachedStringWidths = new Dictionary<float, Dictionary<string, int>>(10);

		
		private Dictionary<float, Dictionary<char, int>> cachedStringBuilderWidths = new Dictionary<float, Dictionary<char, int>>(5);

		
		internal class CachedStringInfo
		{
			public string[] Strings { get; private set; }

			
			public Vector2[] StringDimensions { get; private set; }

			
			public CachedStringInfo(string[] substrings, Font fontUsed)
			{
				this.Strings = substrings;
				this.StringDimensions = new Vector2[this.Strings.Length];
				for (int i = 0; i < this.Strings.Length; i++)
				{
					this.StringDimensions[i] = fontUsed.MeasureString(this.Strings[i]);
					Vector2[] stringDimensions = this.StringDimensions;
					int num = i;
					stringDimensions[num].Y = stringDimensions[num].Y * fontUsed.scale.Y;
				}
			}

			
			public override int GetHashCode()
			{
				return this.Strings.GetHashCode();
			}
		}
	}
}
