using System;
using Sexy;
using Sexy.TodLib;

namespace Lawn
{
	
	internal class DescriptionWidget : Widget
	{
		
		public DescriptionWidget()
		{
			this.mHeight = 0;
		}

		
		public void SetText(ref string theText)
		{
			this.mText = theText;
			Graphics @new = Graphics.GetNew();
			@new.SetFont(Resources.FONT_BRIANNETOD12);
			bool replacementFont = Resources.FONT_BRIANNETOD12 != null && Resources.FONT_BRIANNETOD12.UsesReplacementRenderer;
			int inset = replacementFont ? 6 : 0;
			TRect measureRect = replacementFont
				? new TRect(inset, inset, Math.Max(1, this.mWidth - this.SCROLLBAR_PAD - inset * 2), 0)
				: new TRect(0, 0, this.mWidth - this.SCROLLBAR_PAD, 0);
			this.mHeight = TodStringFile.TodDrawStringWrappedHeight(@new, this.mText, measureRect, Resources.FONT_BRIANNETOD12, new SexyColor(40, 50, 90), DrawStringJustification.DS_ALIGN_LEFT);
			if (replacementFont) this.mHeight += inset * 2;
			@new.PrepareForReuse();
		}

		
		public override void Draw(Graphics g)
		{
			g.HardwareClip();
			GlobalStaticVars.mGlobalContent.SetLocalizeFont(Loc_Font.kArial);
			// 原版位图字体的字形负偏移靠 (-14,-14) 补偿。资源包比例字体的字形轮廓同样可能越过排版原点
			// （顶部升部 / 左侧负 bearing）；必须向内留白而不是画在 0,0 或负坐标，否则硬件裁剪会切掉上沿和左沿。
			bool replacementFont = Resources.FONT_BRIANNETOD12 != null && Resources.FONT_BRIANNETOD12.UsesReplacementRenderer;
			int inset = replacementFont ? 6 : 0;
			TRect textRect = replacementFont
				? new TRect(inset, inset, Math.Max(1, this.mWidth - this.SCROLLBAR_PAD - inset * 2), this.mHeight)
				: new TRect(-14, -14, this.mWidth - this.SCROLLBAR_PAD, this.mHeight);
			TodStringFile.TodDrawStringWrapped(g, this.mText, textRect, Resources.FONT_BRIANNETOD12, new SexyColor(40, 50, 90), DrawStringJustification.DS_ALIGN_LEFT);
			g.EndHardwareClip();
		}

		
		public int SCROLLBAR_PAD = Constants.DescriptionWidget_ScrollBar_Padding;

		
		private string mText = string.Empty;
	}
}
