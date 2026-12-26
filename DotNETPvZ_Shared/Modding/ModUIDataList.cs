using System;
using System.Collections.Generic;
using Sexy;
using Sexy.TodLib;

namespace Lawn.Modding
{
	public sealed class ModDataColumn { public string Title, FontId; public float Weight = 1f; public bool Sortable; internal ModUIRect Rect; }
	public sealed class ModDataListRow
	{
		public string[] Cells; public object Data; public bool Selected, Disabled;
		public ModDataListRow() { this.Cells = new string[0]; }
		public ModDataListRow(object data, params string[] cells) { this.Data = data; this.Cells = cells ?? new string[0]; }
	}
	public sealed class ModDataListSpec
	{
		public int X, Y, Width = 360, Height = 240, RowHeight = 28, PageSize = 8;
		public string Title, FilterPlaceholder = "筛选...", EmptyText = "没有匹配的数据", FontId, Tooltip;
		public ModDataColumn[] Columns = new ModDataColumn[0]; public List<ModDataListRow> Rows = new List<ModDataListRow>();
		public bool ShowFilter = true, ShowHeader = true, ShowPagination = true, Striped = true, MultiColumnSort;
		public Action<ModDataListRow> OnSelect, OnActivate;
		public Action<int> OnPageChanged; public Action<string> OnFilterChanged;
	}
	/// <summary>多列/可排序/可筛选/分页数据列表控制器。Filter 支持用户键盘输入或代码设置；内部维护筛选结果和当前页。</summary>
	public sealed class ModDataList
	{
		public ModCustomWidget Widget { get; internal set; }
		public string[] SelectedIds
		{
			get
			{
				List<string> ids = new List<string>();
				if (this.Spec != null && this.Spec.Rows != null)
				{
					// 行的 Data 是调用方指定的稳定对象；优先取 string Id，其余用 ToString，不返回内部行引用。
					foreach (ModDataListRow row in this.Spec.Rows)
						if (row != null && row.Selected && row.Data != null) { string id = row.Data as string; if (id == null) id = row.Data.ToString(); if (!string.IsNullOrEmpty(id)) ids.Add(id); }
				}
				return ids.ToArray();
			}
		}
		public int PageIndex { get; private set; }
		public int PageCount { get { return Math.Max(1, (this.FilteredRows.Count + this.Spec.PageSize - 1) / Math.Max(1, this.Spec.PageSize)); } }
		public string Filter { get; private set; }
		public int SortColumn = -1; public bool SortDescending;
		public ModDataListSpec Spec { get; private set; }
		public List<ModDataListRow> FilteredRows { get; private set; }
		internal bool EditingFilter;
		private static readonly string[] Empty = new string[0];
		private struct ClipKey : IEquatable<ClipKey>
		{
			public string Text, Font; public int MaxWidth;
			public bool Equals(ClipKey o) { return this.MaxWidth == o.MaxWidth && string.Equals(this.Text, o.Text, StringComparison.Ordinal) && string.Equals(this.Font, o.Font, StringComparison.Ordinal); }
			public override bool Equals(object obj) { return obj is ClipKey && this.Equals((ClipKey)obj); }
			public override int GetHashCode() { unchecked { int h = this.Text != null ? this.Text.GetHashCode() : 0; h = (h * 397) ^ (this.Font != null ? this.Font.GetHashCode() : 0); h = (h * 397) ^ this.MaxWidth; return h; } }
		}
		private readonly Dictionary<ClipKey, string> mClipCache = new Dictionary<ClipKey, string>();
		private const int MaxClipEntries = 2048;
		private static int WidthOf(string text, string font) { return ModDrawApi.MeasureTextWidth(text, font); }
		/// <summary>按列宽截断文本；结果按 (原文, 字体, 列宽) 缓存，未命中时用二分查找而不是逐字符缩短重测。</summary>
		internal string ClippedText(string text, int columnWidth, string font)
		{
			if (string.IsNullOrEmpty(text)) return string.Empty;
			int limit = columnWidth - 10;
			ClipKey key = new ClipKey { Text = text, Font = font ?? string.Empty, MaxWidth = columnWidth };
			string cached;
			if (this.mClipCache.TryGetValue(key, out cached)) return cached;
			string result;
			if (text.Length <= 1 || WidthOf(text, font) <= limit) result = text;
			else
			{
				int lo = 1, hi = text.Length - 1, best = 1;
				while (lo <= hi)
				{
					int mid = lo + (hi - lo) / 2;
					if (WidthOf(text.Substring(0, mid), font) <= limit) { best = mid; lo = mid + 1; }
					else hi = mid - 1;
				}
				result = text.Substring(0, best);
			}
			if (this.mClipCache.Count >= MaxClipEntries) this.mClipCache.Clear();
			this.mClipCache[key] = result;
			return result;
		}
		internal ModDataList(ModDataListSpec spec) { this.Spec = spec; this.Filter = string.Empty; this.FilteredRows = new List<ModDataListRow>(); this.Refilter(false); }
		public void Refresh() { this.Refilter(false); }
		public void SetRows(IEnumerable<ModDataListRow> rows) { this.Spec.Rows = rows != null ? new List<ModDataListRow>(rows) : new List<ModDataListRow>(); this.Refilter(false); }
		public void SetRows(IEnumerable<string[]> rows) { this.Spec.Rows = new List<ModDataListRow>(); if (rows != null) foreach (string[] r in rows) this.Spec.Rows.Add(new ModDataListRow(null, r)); this.Refilter(false); }
		public void SetFilter(string filter) { this.Filter = filter ?? string.Empty; this.Refilter(true); }
		public void NextPage() { if (this.PageIndex + 1 < this.PageCount) { this.PageIndex++; if (this.Spec.OnPageChanged != null) this.Spec.OnPageChanged(this.PageIndex); } }
		public void PrevPage() { if (this.PageIndex > 0) { this.PageIndex--; if (this.Spec.OnPageChanged != null) this.Spec.OnPageChanged(this.PageIndex); } }
		public void SortBy(int column)
		{
			if (column < 0 || column >= this.Spec.Columns.Length || !this.Spec.Columns[column].Sortable) return; if (this.SortColumn == column) this.SortDescending = !this.SortDescending; else { this.SortColumn = column; this.SortDescending = false; } this.ApplySort(); this.PageIndex = Math.Min(this.PageIndex, this.PageCount - 1);
		}
		public string Cell(ModDataListRow row, int column) { return row != null && row.Cells != null && column >= 0 && column < row.Cells.Length && row.Cells[column] != null ? row.Cells[column] : string.Empty; }
		internal void Refilter(bool notify)
		{
			string needle = (this.Filter ?? string.Empty).Trim(); List<ModDataListRow> list = new List<ModDataListRow>();
			foreach (ModDataListRow r in this.Spec.Rows) { if (r == null) continue; if (needle.Length == 0) { list.Add(r); continue; } for (int c = 0; c < (r.Cells != null ? r.Cells.Length : 0); c++) if (this.Cell(r, c).IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0) { list.Add(r); break; } }
			this.FilteredRows = list; this.ApplySort(); this.PageIndex = Math.Max(0, Math.Min(this.PageIndex, this.PageCount - 1)); this.mClipCache.Clear(); if (notify && this.Spec.OnFilterChanged != null) this.Spec.OnFilterChanged(this.Filter);
		}
		private void ApplySort()
		{
			if (this.SortColumn < 0) return; int col = this.SortColumn; bool desc = this.SortDescending; this.FilteredRows.Sort(delegate(ModDataListRow a, ModDataListRow b) { int c = string.Compare(this.Cell(a, col), this.Cell(b, col), StringComparison.OrdinalIgnoreCase); if (c == 0) c = string.Compare(this.Cell(a, 0), this.Cell(b, 0), StringComparison.OrdinalIgnoreCase); return desc ? -c : c; });
		}
		internal int FilterY(ModUIRect r) { return this.Spec.ShowFilter ? r.Y + 28 : -1; }
		internal int HeaderY(ModUIRect r) { return r.Y + 28 + (this.Spec.ShowFilter ? 28 : 0); }
		internal int RowsY(ModUIRect r) { return this.HeaderY(r) + (this.Spec.ShowHeader ? this.Spec.RowHeight : 0); }
		internal ModUIRect FooterRect(ModUIRect r) { return new ModUIRect(r.X + 4, r.Bottom - 26, r.Width - 8, 24); }
	}

	public static partial class ModUIWidgets
	{
		public static ModDataList AddDataList(int panelHandle, ModDataListSpec spec)
		{
			if (spec == null) throw new ArgumentNullException("spec"); if (spec.Width <= 0 || spec.Height <= 0 || spec.RowHeight <= 0) throw new ArgumentOutOfRangeException("spec", "List dimensions and row height must be positive.");
			int available = spec.Height - 28 - (spec.ShowFilter ? 28 : 0) - (spec.ShowHeader ? spec.RowHeight : 0) - 28;
			spec.PageSize = Math.Max(1, Math.Min(spec.PageSize, available / spec.RowHeight)); ModUITheme th = ModUIApi.CurrentTheme; ModDataList list = new ModDataList(spec);
			ModCustomWidget w = new ModCustomWidget { Id = "data_list", Rect = new ModUIRect(spec.X, spec.Y, spec.Width, spec.Height), Focusable = true, Tooltip = spec.Tooltip };
			list.Widget = w; ModCustomWidget cw = w;
			int hitRow = -1, hitColumn = -1, hitPrev = 0, hitNext = 0, hitFilter = 0;
			Action<int, int> hit = delegate(int x, int y)
			{
				hitRow = hitColumn = hitPrev = hitNext = hitFilter = 0; ModUIRect r = cw.Rect; if (!spec.ShowHeader) { } else { ModUIRect hr = new ModUIRect(r.X + 4, list.HeaderY(r), r.Width - 8, spec.RowHeight); if (hr.Contains(x, y)) { float total = 0; foreach (ModDataColumn c in spec.Columns) total += Math.Max(0.01f, c.Weight); float cx = hr.X; for (int i = 0; i < spec.Columns.Length; i++) { float cwid = hr.Width * Math.Max(0.01f, spec.Columns[i].Weight) / total; ModUIRect cr = new ModUIRect((int)cx, hr.Y, (int)Math.Ceiling(cwid), hr.Height); if (cr.Contains(x, y)) { hitColumn = i + 1; break; } cx += cwid; } return; } }
				if (spec.ShowFilter && new ModUIRect(r.X + 4, list.FilterY(r), r.Width - 8, 24).Contains(x, y)) { hitFilter = 1; return; }
				ModUIRect fr = list.FooterRect(r); if (spec.ShowPagination && fr.Contains(x, y)) { if (x < fr.X + fr.Width / 2) hitPrev = 1; else hitNext = 1; return; }
				ModUIRect rows = new ModUIRect(r.X + 4, list.RowsY(r), r.Width - 8, Math.Max(0, fr.Y - list.RowsY(r) - 2)); if (!rows.Contains(x, y)) return; int index = (y - rows.Y) / spec.RowHeight; int start = list.PageIndex * spec.PageSize; if (index >= 0 && index < spec.PageSize && start + index < list.FilteredRows.Count) hitRow = start + index + 1;
			};
			ModDataListRow pressedRow = null;
			Action<ModCustomWidget, ModUIPointerEvent> down = delegate(ModCustomWidget c, ModUIPointerEvent e)
			{
				pressedRow = null; list.EditingFilter = false; hit(e.X, e.Y); if (hitFilter > 0) { list.EditingFilter = true; ModTextInputApi.Start(); return; }
				if (hitColumn > 0) { list.SortBy(hitColumn - 1); return; } if (hitPrev > 0) { list.PrevPage(); return; } if (hitNext > 0) { list.NextPage(); return; }
				if (hitRow > 0) { ModDataListRow row = list.FilteredRows[hitRow - 1]; if (row.Disabled) { hitRow = 0; return; } pressedRow = row; if (!spec.MultiColumnSort) foreach (ModDataListRow rr in spec.Rows) rr.Selected = false; row.Selected = !row.Selected || spec.MultiColumnSort; if (spec.OnSelect != null) spec.OnSelect(row); }
			};
			w.OnPointerDown = down;
			w.OnClick = delegate(ModCustomWidget c, ModUIPointerEvent e)
			{
				var row = pressedRow;
				pressedRow = null;
				if (row == null || row.Disabled) return;
				hit(e.X, e.Y);
				if (hitRow > 0 && ReferenceEquals(row, list.FilteredRows[hitRow - 1])) spec.OnActivate?.Invoke(row);
			};
			w.OnWheel = delegate(ModCustomWidget c, ModUIPointerEvent e) { if (e.DeltaY < 0) list.NextPage(); else list.PrevPage(); e.Handled = true; };
			w.OnKeyDown = delegate(ModCustomWidget c, int key)
			{
				bool editing = list.EditingFilter; string f = list.Filter ?? string.Empty;
				if (key == 8) { if (f.Length > 0) { list.SetFilter(f.Substring(0, f.Length - 1)); } return true; }
				if (key == 27) { if (editing) { list.EditingFilter = false; ModTextInputApi.Stop(); return true; } return false; }
				if (key == 37 || key == 33) { list.PrevPage(); return true; } if (key == 39 || key == 34) { list.NextPage(); return true; }
				if (key >= 32 && key <= 126) { if (!editing) { list.EditingFilter = true; } list.SetFilter(f + (char)key); return true; }
				return false;
			};
			w.OnTextInput = delegate(string text)
			{
				if (string.IsNullOrEmpty(text)) return false;
				list.EditingFilter = true;
				list.SetFilter((list.Filter ?? string.Empty) + text);
				return true;
			};
			w.OnBlur = delegate(ModCustomWidget c, ModUIPointerEvent e) { list.EditingFilter = false; ModTextInputApi.Stop(); };
			w.OnDraw = delegate(ModCustomWidget c, ModDrawContext d)
			{
				ModUIRect r = c.Rect; ModUIPaint.RoundedRect(r, th.CornerRadius, th.PanelBackground); ModUIPaint.RoundedOutline(r, th.CornerRadius, c.IsFocused ? th.BorderHover : th.Border); string font = spec.FontId ?? th.FontId; int fh = ModDrawApi.MeasureTextHeight(font);
				ModDrawApi.DrawText(spec.Title ?? string.Empty, r.X + 8, r.Y + Math.Max(2, (28 - fh) / 2), th.PanelTitle, DrawStringJustification.DS_ALIGN_LEFT, 1f, font);
				if (spec.ShowFilter) { ModUIRect fr = new ModUIRect(r.X + 4, list.FilterY(r), r.Width - 8, 24); ModUIPaint.RoundedRect(fr, 3, th.SurfacePressed); ModUIPaint.RoundedOutline(fr, 3, c.IsFocused ? th.BorderHover : th.Border); string ft = string.IsNullOrEmpty(list.Filter) ? spec.FilterPlaceholder : list.Filter; ModDrawApi.DrawText(ft + (list.EditingFilter ? "_" : string.Empty), fr.X + 6, fr.Y + Math.Max(0, (24 - fh) / 2), string.IsNullOrEmpty(list.Filter) ? th.TextMuted : th.Text, DrawStringJustification.DS_ALIGN_LEFT, 1f, font); if (!string.IsNullOrEmpty(list.Filter)) ModDrawApi.DrawText("x", fr.Right - 16, fr.Y + Math.Max(0, (24 - fh) / 2), th.TextMuted, DrawStringJustification.DS_ALIGN_CENTER, 1f, font); }
				if (spec.ShowHeader && spec.Columns.Length > 0)
				{
					ModUIRect hr = new ModUIRect(r.X + 4, list.HeaderY(r), r.Width - 8, spec.RowHeight); ModUIPaint.RoundedRect(hr, 2, th.Surface); float total = 0; foreach (ModDataColumn cc in spec.Columns) total += Math.Max(0.01f, cc.Weight); float cx = hr.X;
					for (int i = 0; i < spec.Columns.Length; i++)
					{
						ModDataColumn cc = spec.Columns[i]; float cwid = hr.Width * Math.Max(0.01f, cc.Weight) / total; ModUIRect cr = new ModUIRect((int)cx, hr.Y, (int)Math.Ceiling(cwid) - 1, hr.Height); cc.Rect = cr; ModDrawApi.FillRect(cr.Right, cr.Y + 3, 1, cr.Height - 6, th.Border); string title = (cc.Title ?? string.Empty) + (list.SortColumn == i ? (list.SortDescending ? " v" : " ^") : (cc.Sortable ? " <>": string.Empty)); ModDrawApi.DrawText(title, cr.X + 5, cr.Y + Math.Max(0, (cr.Height - fh) / 2), th.BorderHover, DrawStringJustification.DS_ALIGN_LEFT, 1f, cc.FontId ?? font); cx += cwid;
					}
				}
				ModUIRect footer = list.FooterRect(r), rows = new ModUIRect(r.X + 4, list.RowsY(r), r.Width - 8, Math.Max(0, footer.Y - list.RowsY(r) - 2)); int start = list.PageIndex * spec.PageSize;
				if (list.FilteredRows.Count == 0)
				{
					ModDrawApi.DrawText(spec.EmptyText ?? string.Empty, rows.X + rows.Width / 2, rows.Y + Math.Max(8, rows.Height / 2 - fh / 2), th.TextMuted, DrawStringJustification.DS_ALIGN_CENTER, 1f, font);
				}
				else
				{
					ModDrawApi.SetClipRect(rows.X + 1, rows.Y + 1, Math.Max(0, rows.Width - 2), Math.Max(0, rows.Height - 2)); try
					{
						float total = 0; for (int ci = 0; ci < spec.Columns.Length; ci++) total += Math.Max(0.01f, spec.Columns[ci].Weight); if (total <= 0) total = 1;
						for (int k = 0; k < spec.PageSize && start + k < list.FilteredRows.Count; k++)
						{
							int ry = rows.Y + k * spec.RowHeight; if (ry >= rows.Bottom) break; if (ry + spec.RowHeight <= rows.Y) continue;
							ModDataListRow row = list.FilteredRows[start + k]; ModUIRect rr = new ModUIRect(rows.X, ry, rows.Width, spec.RowHeight); SexyColor fill = row.Selected ? th.SurfaceSelected : (row.Disabled ? th.SurfaceDisabled : (spec.Striped && (k & 1) == 1 ? th.Surface : new SexyColor(0, 0, 0, 0))); if (fill.mAlpha > 0) ModDrawApi.FillRect(rr.X, rr.Y + 1, rr.Width, rr.Height - 2, fill);
							float cx = rr.X;
							for (int col = 0; col < spec.Columns.Length; col++)
							{
								float cwid = rr.Width * Math.Max(0.01f, spec.Columns[col].Weight) / total; int cw = (int)Math.Ceiling(cwid) - 1; string colFont = spec.Columns[col].FontId ?? font; string txt = list.ClippedText(list.Cell(row, col), cw, colFont); ModDrawApi.DrawText(txt, (int)cx + 5, ry + Math.Max(0, (spec.RowHeight - fh) / 2), row.Disabled ? th.TextDisabled : th.Text, DrawStringJustification.DS_ALIGN_LEFT, 1f, colFont); if (col > 0) ModDrawApi.FillRect((int)cx, ry + 4, 1, spec.RowHeight - 8, th.SurfaceHover); cx += cwid;
							}
						}
					} finally { ModDrawApi.ClearClipRect(); }
				}
				if (spec.ShowPagination)
				{
					int py = footer.Y + Math.Max(2, (24 - fh) / 2); ModDrawApi.DrawText("<", footer.X + 12, py, list.PageIndex > 0 ? th.Accent : th.TextDisabled, DrawStringJustification.DS_ALIGN_CENTER, 1f, font); ModDrawApi.DrawText((list.PageIndex + 1) + " / " + list.PageCount + "  共" + list.FilteredRows.Count + "项", footer.X + footer.Width / 2, py, th.Text, DrawStringJustification.DS_ALIGN_CENTER, 1f, font); ModDrawApi.DrawText(">", footer.Right - 12, py, list.PageIndex + 1 < list.PageCount ? th.Accent : th.TextDisabled, DrawStringJustification.DS_ALIGN_CENTER, 1f, font);
				}
				// 右侧细滚动条：按当前页/总页数显示位置，滚动或翻页后同步移动。
				if (list.FilteredRows.Count > 0)
				{
					int trackX = r.Right - 6, trackTop = list.RowsY(r), trackH = Math.Max(8, Math.Min(footer.Y, r.Bottom - 4) - trackTop - 2), trackW = 3;
					ModUIPaint.RoundedRect(new ModUIRect(trackX, trackTop, trackW, trackH), 1, th.SurfacePressed);
					float progress = list.PageCount <= 1 ? 0f : (float)list.PageIndex / (list.PageCount - 1); int thumbH = Math.Max(12, trackH / Math.Max(1, list.PageCount)); int thumbY = trackTop + (int)((trackH - thumbH) * progress);
					ModUIPaint.RoundedRect(new ModUIRect(trackX, thumbY, trackW, thumbH), 1, th.Accent);
				}
			};
			ModUIFramework.AddWidget(w, panelHandle, spec.Tooltip); return list;
		}
	}
}
