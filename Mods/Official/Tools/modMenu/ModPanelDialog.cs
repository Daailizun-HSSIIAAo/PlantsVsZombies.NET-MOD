// ============================================================================
// ModPanelDialog —— MOD 面板公共基类（游戏侧）
//
// MOD 菜单（ModMenuDialog）与 MOD 详情（ModDetailDialog）两个面板共用的交互骨架：
//   * 顶部搜索按钮（点击调起输入法，PC 键盘 / Android 软键盘，实时过滤分页）；
//   * 单列整行按钮网格（每页最多 PageSize 项），底部「上一页 / 关闭 页码 / 下一页」；
//   * 页面可带信息文本行（MOD 详情的概览/配置/功能段提示等）；
//   * 面板高度固定，不随内容增长。
// 子类只需：构造时登记整行按钮、实现 BuildPages()、处理 OnRowButton()。
// ============================================================================
using System;
using System.Collections.Generic;
using System.Text;
using Microsoft.Xna.Framework;
using Sexy;
using Sexy.TodLib;

namespace Lawn
{
	internal abstract class ModPanelDialog : LawnDialog, ButtonListener
	{
		/// <summary>每页最多整行按钮数（保证中文标签空间充足）。</summary>
		protected const int PageSize = 4;

		private const int CloseButtonId = 1000;
		private const int PrevButtonId = 3000;
		private const int NextButtonId = 3001;
		private const int SearchButtonId = 3002;
		private const int RowButtonIdBase = 10000;

		/// <summary>一页：标题 + 信息文本行 + 整行按钮 id 列表。</summary>
		protected sealed class PanelPage
		{
			public string Title = string.Empty;
			public readonly List<string> InfoLines = new List<string>();
			public readonly List<int> Entries = new List<int>();
		}

		private readonly List<PanelPage> mPages = new List<PanelPage>();
		private readonly List<LawnStoneButton> mRowButtons = new List<LawnStoneButton>();
		private readonly Dictionary<int, LawnStoneButton> mRowButtonMap = new Dictionary<int, LawnStoneButton>();
		private readonly List<int> mCurrentEntries = new List<int>();
		private readonly List<string> mCurrentInfoLines = new List<string>();
		private LawnStoneButton mCloseButton;
		private LawnStoneButton mPrevButton;
		private LawnStoneButton mNextButton;
		private LawnStoneButton mSearchButton;
		private string mStatus = string.Empty;
		private string mCurrentTitle = string.Empty;
		private string mSearchText = string.Empty;
		private bool mSearchActive;
		private int mPage;
		private int mPageCount = 1;
		private int mTitleY;
		private int mInfoY;
		private int mGridY;
		private int mLineHeight;
		private int mInfoScrollLine;
		private int mVisibleInfoLines;
		private bool mInfoDragging;
		private float mInfoDragStartY;
		private int mInfoDragStartLine;
		private float mInfoIndicatorAlpha;
		private int mInfoIndicatorHold;

		/// <summary>信息文本区同时显示的行数上限；实际可见行数还会受面板高度可容纳的行数限制。只有此上限小于信息总行数时才允许触摸上下滑动查看；默认的 int.MaxValue 表示不额外限制上限，此时可见行数由高度决定，且不会启用触摸滚动。</summary>
		protected virtual int MaxVisibleInfoLines { get { return int.MaxValue; } }

		protected ModPanelDialog(LawnApp theApp, int theDialogId, string theDialogTitle)
			// 标题栏文字由本类 Draw 手动绘制（mCurrentTitle，随分页变化），
			// 故不给 base 传标题，避免 LawnDialog.Draw 再画一遍造成双标题。
			: base(theApp, null, theDialogId, true, "", "", "", 0)
		{
			this.mTextAlign = 1;
			this.mVerticalCenterText = false;
			this.mCloseButton = GameButton.MakeButton(CloseButtonId, this, "关闭");
			this.mPrevButton = GameButton.MakeButton(PrevButtonId, this, "上一页");
			this.mNextButton = GameButton.MakeButton(NextButtonId, this, "下一页");
			if (this.ShowSearchButton)
			{
				this.mSearchButton = GameButton.MakeButton(SearchButtonId, this, "Search: 点击输入");
			}
		}

		/// <summary>是否显示顶部搜索按钮（详情面板等无需搜索的面板可覆写为 false）。</summary>
		protected virtual bool ShowSearchButton
		{
			get { return true; }
		}

		/// <summary>登记一个整行按钮（自动分配 id），返回按钮。</summary>
		protected LawnStoneButton AddRowButton(string theLabel)
		{
			int id = RowButtonIdBase + this.mRowButtons.Count;
			LawnStoneButton btn = GameButton.MakeButton(id, this, theLabel);
			this.RegisterRowButton(btn);
			return btn;
		}

		/// <summary>登记子类自建的整行按钮（按钮需以 this 为监听、id 唯一）。</summary>
		protected void RegisterRowButton(LawnStoneButton theButton)
		{
			this.mRowButtons.Add(theButton);
			this.mRowButtonMap.Add(theButton.mId, theButton);
		}

		/// <summary>设置底部状态提示（执行结果等），随下次重建保留。</summary>
		protected void SetStatus(string theStatus)
		{
			this.mStatus = theStatus ?? string.Empty;
			this.MarkDirty();
		}

		/// <summary>更新对话框标题栏文本。</summary>
		protected void SetDialogTitle(string theTitle)
		{
			this.mCurrentTitle = TodStringFile.TodStringTranslate(theTitle);
			this.MarkDirty();
		}

		/// <summary>按按钮 id 取整行按钮（找不到返回 null）。</summary>
		protected LawnStoneButton FindRowButton(int theId)
		{
			LawnStoneButton btn;
			return this.mRowButtonMap.TryGetValue(theId, out btn) ? btn : null;
		}

		/// <summary>当前搜索词（已 Trim）。</summary>
		protected string SearchQuery
		{
			get { return this.mSearchText.Trim(); }
		}

		/// <summary>当前页码（0 起）。</summary>
		protected int PageIndex
		{
			get { return this.mPage; }
		}

		/// <summary>设置页码（不触发重建；配合 RebuildPages 使用）。</summary>
		protected void SetPage(int thePage)
		{
			this.mPage = thePage;
		}

		/// <summary>清除搜索关键字与状态提示（不重建分页；由调用方决定后续跳页/重建）。</summary>
		protected void ResetSearch()
		{
			this.mSearchText = string.Empty;
			this.mStatus = string.Empty;
		}

		/// <summary>子类实现：按当前搜索词与自身状态生成全部分页。</summary>
		protected abstract List<PanelPage> BuildPages();

		/// <summary>子类可覆写面板高度（默认 300，设计像素）。</summary>
		protected virtual int GetPreferredHeightDesign()
		{
			return 300;
		}

		public override int GetPreferredHeight(int theWidth)
		{
			int desired = (int)Constants.InvertAndScale((float)this.GetPreferredHeightDesign());
			// 游戏为横屏渲染，屏幕高 = BackBufferSize.X；面板高度封顶到 97% 防止超出屏幕。
			int maxHeight = (int)((float)Constants.BackBufferSize.X * 0.97f);
			return Math.Min(desired, maxHeight);
		}

		protected static bool ContainsIgnoreCase(string theText, string theQuery)
		{
			return !string.IsNullOrEmpty(theText) && theText.IndexOf(theQuery, StringComparison.OrdinalIgnoreCase) >= 0;
		}

		/// <summary>按像素宽度把文本折成多行（中文逐字、英文按字符累积）。</summary>
		protected List<string> WrapText(string theText, int theMaxWidth, int theMaxLines)
		{
			List<string> lines = new List<string>();
			if (string.IsNullOrEmpty(theText) || theMaxWidth <= 0)
			{
				return lines;
			}
			// 用游戏自身的宽度估算（StringWidth = 字符数 × 本地化字号，设计像素单位），与布局常量同单位。
			GlobalStaticVars.mGlobalContent.SetLocalizeFont(Loc_Font.kYahei);
			Font font = Resources.FONT_DWARVENTODCRAFT15;
			StringBuilder sb = new StringBuilder();
			foreach (char c in theText)
			{
				if (c == '\n')
				{
					lines.Add(sb.ToString());
					sb.Length = 0;
					continue;
				}
				sb.Append(c);
				if (sb.Length > 1 && font.StringWidth(sb.ToString()) > theMaxWidth)
				{
					lines.Add(sb.ToString(0, sb.Length - 1));
					// 溢出字符作为下一行首字符；必须清空已加入上一行的内容，否则旧实现会把上一行内容再次带入后续行导致简介重复。
					sb.Length = 0;
					sb.Append(c);
				}
			}
			if (sb.Length > 0)
			{
				lines.Add(sb.ToString());
			}
			if (theMaxLines > 0 && lines.Count > theMaxLines)
			{
				List<string> truncated = lines.GetRange(0, theMaxLines);
				string last = truncated[theMaxLines - 1];
				const string ellipsis = "...";
				GlobalStaticVars.mGlobalContent.SetLocalizeFont(Loc_Font.kYahei);
				while (last.Length > 0 && font.StringWidth(last + ellipsis) > theMaxWidth)
				{
					last = last.Substring(0, last.Length - 1);
				}
				truncated[theMaxLines - 1] = last + ellipsis;
				return truncated;
			}
			return lines;
		}

		/// <summary>按当前搜索词与页码重建可见项、按钮与导航状态。</summary>
		protected void RebuildPages()
		{
			this.mPages.Clear();
			this.mInfoScrollLine = 0;
			this.mInfoIndicatorAlpha = 0f; this.mInfoIndicatorHold = 0;
			this.mPages.AddRange(this.BuildPages());
			this.mPageCount = Math.Max(1, this.mPages.Count);
			if (this.mPage < 0)
			{
				this.mPage = 0;
			}
			if (this.mPage >= this.mPageCount)
			{
				this.mPage = this.mPageCount - 1;
			}
			PanelPage pg = this.mPages[this.mPage];
			this.mCurrentTitle = pg.Title ?? string.Empty;
			this.mCurrentInfoLines.Clear();
			this.mCurrentInfoLines.AddRange(pg.InfoLines);
			this.mCurrentEntries.Clear();
			this.mCurrentEntries.AddRange(pg.Entries);
			foreach (LawnStoneButton btn in this.mRowButtons)
			{
				btn.SetVisible(false);
			}
			foreach (int id in this.mCurrentEntries)
			{
				LawnStoneButton btn = this.FindRowButton(id);
				if (btn != null)
				{
					btn.SetVisible(true);
				}
			}
			bool paged = this.mPageCount > 1;
			this.mPrevButton.SetVisible(paged);
			this.mPrevButton.SetDisabled(!paged || this.mPage <= 0);
			this.mNextButton.SetVisible(paged);
			this.mNextButton.SetDisabled(!paged || this.mPage >= this.mPageCount - 1);
			this.mCloseButton.mLabel = paged ? ("关闭 " + (this.mPage + 1) + "/" + this.mPageCount) : "关闭";
			this.UpdateSearchButtonLabel();
			this.MarkDirty();
		}

		private void UpdateSearchButtonLabel()
		{
			if (this.mSearchButton == null)
			{
				return;
			}
			if (this.mSearchActive)
			{
				this.mSearchButton.mLabel = "Search: " + (string.IsNullOrEmpty(this.mSearchText) ? "请输入关键字" : this.mSearchText) + " (回车完成)";
			}
			else if (!string.IsNullOrEmpty(this.mSearchText))
			{
				this.mSearchButton.mLabel = "Search: " + this.mSearchText + " (再点清除)";
			}
			else
			{
				this.mSearchButton.mLabel = "Search: 点击输入";
			}
		}

		private void StartSearchInput()
		{
			this.mSearchActive = true;
			this.UpdateSearchButtonLabel();
			// 不直接引用 MonoGame.IMEHelper.*（由 LAWN 侧桥接），否则 Android 关闭/搜索时 JIT 找不到该程序集崩溃。
			Lawn.Modding.ModTextInputApi.Start();
		}

		private void StopSearchInput()
		{
			if (!this.mSearchActive)
			{
				return;
			}
			this.mSearchActive = false;
			this.UpdateSearchButtonLabel();
			Lawn.Modding.ModTextInputApi.Stop();
		}

		private void ApplySearchChanged()
		{
			this.mPage = 0;
			this.mStatus = string.Empty;
			this.RebuildPages();
			this.Resize(this.mX, this.mY, this.mWidth, this.mHeight);
		}

		public override void KeyChar(SexyChar theChar)
		{
			base.KeyChar(theChar);
			if (!this.mSearchActive)
			{
				return;
			}
			string s = theChar.ToString();
			if (s == "\r" || s == "\n")
			{
				this.StopSearchInput();
				return;
			}
			if (s == "\b")
			{
				if (this.mSearchText.Length > 0)
				{
					this.mSearchText = this.mSearchText.Substring(0, this.mSearchText.Length - 1);
					this.ApplySearchChanged();
				}
				return;
			}
			if (string.IsNullOrEmpty(s))
			{
				return;
			}
			StringBuilder sb = new StringBuilder(this.mSearchText);
			foreach (char c in s)
			{
				if (c < 32 || c == 127)
				{
					continue;
				}
				if (sb.Length >= 24)
				{
					break;
				}
				sb.Append(c);
			}
			if (sb.ToString() != this.mSearchText)
			{
				this.mSearchText = sb.ToString();
				this.ApplySearchChanged();
			}
		}

		public override void Dispose()
		{
			this.StopSearchInput();
			foreach (LawnStoneButton btn in this.mRowButtons)
			{
				btn.Dispose();
			}
			if (this.mCloseButton != null)
			{
				this.mCloseButton.Dispose();
			}
			if (this.mPrevButton != null)
			{
				this.mPrevButton.Dispose();
			}
			if (this.mNextButton != null)
			{
				this.mNextButton.Dispose();
			}
			if (this.mSearchButton != null)
			{
				this.mSearchButton.Dispose();
			}
			base.Dispose();
		}

		public override void AddedToManager(WidgetManager theWidgetManager)
		{
			base.AddedToManager(theWidgetManager);
			foreach (LawnStoneButton btn in this.mRowButtons)
			{
				this.AddWidget(btn);
			}
			this.AddWidget(this.mCloseButton);
			this.AddWidget(this.mPrevButton);
			this.AddWidget(this.mNextButton);
			if (this.mSearchButton != null)
			{
				this.AddWidget(this.mSearchButton);
			}
		}

		public override void RemovedFromManager(WidgetManager theWidgetManager)
		{
			foreach (LawnStoneButton btn in this.mRowButtons)
			{
				this.RemoveWidget(btn);
			}
			this.RemoveWidget(this.mCloseButton);
			this.RemoveWidget(this.mPrevButton);
			this.RemoveWidget(this.mNextButton);
			if (this.mSearchButton != null)
			{
				this.RemoveWidget(this.mSearchButton);
			}
			base.RemovedFromManager(theWidgetManager);
		}

		public override void Resize(int theX, int theY, int theWidth, int theHeight)
		{
			base.Resize(theX, theY, theWidth, theHeight);
			this.mLineHeight = (int)Constants.InvertAndScale(16f);
			// 紧凑顶部：标题画在标题牌正下方（与 LawnDialog 标题文字同高），
			// 不用 GetTop()（其含 InvertAndScale(54) 预留，横屏 480 高下会把内容顶出屏幕）。
			int contentTop = Constants.DIALOG_HEADER_OFFSET + this.mContentInsets.mTop + this.mBackgroundInsets.mTop + 6;
			this.mTitleY = contentTop;
			int buttonH = (int)Constants.InvertAndScale(24f);
			int gap = (int)Constants.InvertAndScale(3f);
			int margin = (int)Constants.InvertAndScale(34f);
			int colGap = (int)Constants.InvertAndScale(8f);
			int fullW = this.mWidth - margin * 2;
			// 无搜索按钮（ShowSearchButton=false，如详情面板）时，信息行上移占满空档
			int contentBottom = this.mTitleY + this.mLineHeight;
			if (this.mSearchButton != null)
			{
				int searchY = contentBottom + (int)Constants.InvertAndScale(4f);
				this.mSearchButton.Resize(margin, searchY, fullW, buttonH);
				contentBottom = searchY + buttonH;
			}
			this.mInfoY = contentBottom + (int)Constants.InvertAndScale(6f);
			// 信息区可用高度由底部导航按钮上沿决定，按实际缩放后的行高动态决定可见行数，避免下方大片空白。
			int navY = this.mHeight - (int)Constants.InvertAndScale(56f);
			int lineStep = this.mLineHeight + (int)Constants.InvertAndScale(2f);
			int fitRows = Math.Max(1, (navY - this.mInfoY - (int)Constants.InvertAndScale(6f)) / Math.Max(1, lineStep));
			int capacity = Math.Min(this.MaxVisibleInfoLines, fitRows);
			this.mVisibleInfoLines = Math.Min(this.mCurrentInfoLines.Count, Math.Max(0, capacity));
			if (this.mVisibleInfoLines >= this.mCurrentInfoLines.Count) this.mInfoScrollLine = 0;
			else this.mInfoScrollLine = Math.Max(0, Math.Min(this.mInfoScrollLine, this.mCurrentInfoLines.Count - this.mVisibleInfoLines));
			this.mGridY = this.mInfoY + this.mVisibleInfoLines * (this.mLineHeight + (int)Constants.InvertAndScale(2f)) + (int)Constants.InvertAndScale(4f);
			int colW = fullW;
			foreach (LawnStoneButton btn in this.mRowButtons)
			{
				btn.Resize(-10000, -10000, colW, buttonH);
			}
			int rowCount = Math.Min(PageSize, this.mCurrentEntries.Count);
			for (int local = 0; local < rowCount; local++)
			{
				LawnStoneButton btn = this.FindRowButton(this.mCurrentEntries[local]);
				if (btn == null)
				{
					continue;
				}
				btn.Resize(margin, this.mGridY + local * (buttonH + gap), colW, buttonH);
			}
			// 导航按钮固定在底部（与 LawnDialog 的 yes/no 按钮同位），不随网格高度下移，
			// 保证任意信息行数下「上一页/关闭/下一页」都留在屏幕内。
			if (this.mPageCount > 1)
			{
				int navW = (fullW - colGap * 2) / 3;
				this.mPrevButton.Resize(margin, navY, navW, buttonH);
				this.mCloseButton.Resize(margin + navW + colGap, navY, navW, buttonH);
				this.mNextButton.Resize(margin + (navW + colGap) * 2, navY, navW, buttonH);
			}
			else
			{
				this.mPrevButton.Resize(-10000, -10000, colW, buttonH);
				this.mNextButton.Resize(-10000, -10000, colW, buttonH);
				this.mCloseButton.Resize(margin, navY, fullW, buttonH);
			}
		}

		public override void Draw(Graphics g)
		{
			base.Draw(g);
			GlobalStaticVars.mGlobalContent.SetLocalizeFont(Loc_Font.kYahei);
			if (!string.IsNullOrEmpty(this.mStatus))
			{
				TodCommon.TodDrawString(g, this.mStatus, this.mWidth / 2, this.mTitleY, Resources.FONT_DWARVENTODCRAFT15, new SexyColor(120, 235, 150), DrawStringJustification.DS_ALIGN_CENTER);
			}
			else
			{
				TodCommon.TodDrawString(g, this.mCurrentTitle, this.mWidth / 2, this.mTitleY, Resources.FONT_DWARVENTODCRAFT15, new SexyColor(224, 187, 98), DrawStringJustification.DS_ALIGN_CENTER);
			}
			int margin = (int)Constants.InvertAndScale(34f);
			int infoY = this.mInfoY;
			int visibleCount = Math.Max(0, this.mVisibleInfoLines);
			int lastVisible = Math.Min(this.mCurrentInfoLines.Count, this.mInfoScrollLine + visibleCount);
			for (int index = this.mInfoScrollLine; index < lastVisible; index++)
			{
				string line = this.mCurrentInfoLines[index];
				if (!string.IsNullOrEmpty(line))
				{
					TodCommon.TodDrawString(g, line, margin, infoY, Resources.FONT_DWARVENTODCRAFT15, new SexyColor(185, 190, 210), DrawStringJustification.DS_ALIGN_LEFT);
				}
				infoY += this.mLineHeight + (int)Constants.InvertAndScale(2f);
			}
			if (this.mCurrentInfoLines.Count > visibleCount && visibleCount > 0 && this.mInfoIndicatorAlpha > 0f)
			{
				// 使用原版 ScrollWidget 同一张白色滚动指示图与三段拉伸绘制，仅在触摸拖动后闪现并淡出；不显示任何范围文字。
				Image indicator = AtlasResources.IMAGE_SCROLL_INDICATOR;
				int alpha = Math.Max(0, Math.Min(255, (int)(255f * this.mInfoIndicatorAlpha)));
				if (indicator != null && alpha > 0)
				{
					int step = this.mLineHeight + (int)Constants.InvertAndScale(2f);
					int trackHeight = Math.Max(indicator.mHeight, visibleCount * step - (int)Constants.InvertAndScale(4f));
					int totalHeight = Math.Max(trackHeight + 1, this.mCurrentInfoLines.Count * step);
					int thumbHeight = Math.Max(indicator.mHeight, trackHeight * visibleCount / Math.Max(visibleCount + 1, this.mCurrentInfoLines.Count));
					thumbHeight = Math.Min(trackHeight, thumbHeight);
					int maxScroll = Math.Max(1, this.mCurrentInfoLines.Count - visibleCount);
					int thumbY = this.mInfoY + (trackHeight - thumbHeight) * this.mInfoScrollLine / maxScroll;
					int indicatorX = this.mWidth - margin;
					Color oldColor = g.mColor;
					try
					{
						g.SetColor(new SexyColor(255, 255, 255, (byte)alpha));
						ScrollWidget.DrawVerticalStretchableImage(g, indicator, new TRect(indicatorX, thumbY, indicator.mWidth, thumbHeight));
					}
					finally { g.SetColor(oldColor); }
				}
			}
			GlobalStaticVars.mGlobalContent.SetLocalizeFont(Loc_Font.kYahei);
		}

		private void FlashInfoIndicator() { this.mInfoIndicatorAlpha = 1f; this.mInfoIndicatorHold = 55; }
		public override void Update()
		{
			base.Update();
			if (this.mInfoIndicatorHold > 0) { this.mInfoIndicatorHold--; this.mInfoIndicatorAlpha = 1f; }
			else if (this.mInfoIndicatorAlpha > 0f) { this.mInfoIndicatorAlpha = Math.Max(0f, this.mInfoIndicatorAlpha - 0.035f); this.MarkDirty(); }
		}

		private int InfoLineStep { get { return this.mLineHeight + (int)Constants.InvertAndScale(2f); } }
		private bool InInfoTextArea(float theY)
		{
			int visible = Math.Min(this.mCurrentInfoLines.Count, Math.Max(0, this.MaxVisibleInfoLines));
			return visible > 0 && this.mCurrentInfoLines.Count > visible && theY >= this.mInfoY - 6 && theY <= this.mInfoY + visible * this.InfoLineStep + 6;
		}
		/// <summary>触摸滑动浏览长文本：仅当 MaxVisibleInfoLines 小于信息总行数时生效，在信息文本区域按下并上下拖动，松手停在当前位置；与选卡列表的触摸滑动手势一致。默认或详情面板的 int.MaxValue 不会进入该分支。</summary>
		public override void TouchBegan(_Touch touch)
		{
			if (this.InInfoTextArea(touch.location.Y))
			{
				this.mInfoDragging = true; this.mInfoDragStartY = touch.location.Y; this.mInfoDragStartLine = this.mInfoScrollLine; this.mStatus = string.Empty; return;
			}
			base.TouchBegan(touch);
		}
		public override void TouchMoved(_Touch touch)
		{
			if (this.mInfoDragging)
			{
				int capacity = Math.Max(0, Math.Min(this.mCurrentInfoLines.Count, this.MaxVisibleInfoLines)); int max = Math.Max(0, this.mCurrentInfoLines.Count - capacity);
				float draggedUp = this.mInfoDragStartY - touch.location.Y; int deltaLines = (int)Math.Round(draggedUp / Math.Max(1, this.InfoLineStep));
				int next = Math.Max(0, Math.Min(max, this.mInfoDragStartLine + deltaLines));
				if (next != this.mInfoScrollLine) { this.mInfoScrollLine = next; this.FlashInfoIndicator(); this.MarkDirty(); }
				return;
			}
			base.TouchMoved(touch);
		}
		public override void TouchEnded(_Touch touch)
		{
			if (this.mInfoDragging) { this.mInfoDragging = false; return; }
			base.TouchEnded(touch);
		}
		public override void TouchesCanceled()
		{
			if (this.mInfoDragging) { this.mInfoDragging = false; return; }
			base.TouchesCanceled();
		}

		public override void ButtonPress(int theId)
		{
			this.mApp.PlaySample(Resources.SOUND_GRAVEBUTTON);
		}

		public override void ButtonDepress(int theId)
		{
			if (theId == CloseButtonId)
			{
				this.StopSearchInput();
				this.OnCloseDialog();
				return;
			}
			if (theId == PrevButtonId || theId == NextButtonId)
			{
				int nextPage = this.mPage + (theId == NextButtonId ? 1 : -1);
				if (nextPage >= 0 && nextPage < this.mPageCount)
				{
					this.mPage = nextPage;
					this.mStatus = string.Empty;
					this.RebuildPages();
					this.Resize(this.mX, this.mY, this.mWidth, this.mHeight);
				}
				return;
			}
			if (theId == SearchButtonId)
			{
				if (this.mSearchActive)
				{
					this.StopSearchInput();
				}
				else if (!string.IsNullOrEmpty(this.mSearchText))
				{
					this.mSearchText = string.Empty;
					this.ApplySearchChanged();
				}
				else
				{
					this.StartSearchInput();
				}
				this.MarkDirty();
				return;
			}
			this.OnRowButton(theId);
		}

		/// <summary>子类处理整行按钮点击（id 来自 AddRowButton 返回值 mId）。</summary>
		protected abstract void OnRowButton(int theId);

		/// <summary>关闭按钮/返回键：子类决定如何关闭（Kill 自身对话框等）。</summary>
		protected abstract void OnCloseDialog();

		public override bool BackButtonPress()
		{
			this.StopSearchInput();
			this.OnCloseDialog();
			return true;
		}

		public override void KeyDown(KeyCode theKey)
		{
			if (theKey == KeyCode.KEYCODE_ESCAPE)
			{
				if (this.mSearchActive)
				{
					this.StopSearchInput();
				}
				else if (!string.IsNullOrEmpty(this.mSearchText))
				{
					this.mSearchText = string.Empty;
					this.ApplySearchChanged();
				}
				else
				{
					this.OnCloseDialog();
				}
			}
		}
	}
}
