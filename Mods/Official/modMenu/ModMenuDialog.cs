// ============================================================================
// ModMenuDialog —— 原版风格 MOD 菜单（游戏侧，纯 MOD 分类列表）
//
// 结构（两级界面解耦，MOD 内容的唯一入口在此）：
//   * 列表页（纯分类页，自动分页，每页最多 PageSize 项）：每个已加载 MOD 一个
//     入口按钮（名称 | 作者）；
//     列表页不放任何单个 MOD 的具体内容，翻页只在列表内进行；
//   * 点击任一 MOD 入口 → 打开二级界面「MOD 详情」面板（LawnApp.DoModDetailDialog），
//     该 MOD 的配置项与功能项全部在详情面板内呈现，不再混入本菜单翻页；
//   * 顶部搜索按钮：按关键字过滤 MOD（id / 名称 / 作者 / 描述），结果自动分页；
//     搜索状态下点击 MOD 打开其详情面板，搜索状态保留（关闭详情后面板仍显示搜索结果）。
// 面板高度固定，不随 MOD 数量增长。
// ============================================================================
using System;
using System.Collections.Generic;
using Lawn.Modding;
using Sexy;
using Sexy.TodLib;

namespace Lawn
{
	internal class ModMenuDialog : ModPanelDialog
	{
		private readonly List<ModInfo> mMods;
		private readonly List<LawnStoneButton> mModButtons = new List<LawnStoneButton>();

		public ModMenuDialog(LawnApp theApp) : base(theApp, (int)Dialogs.DIALOG_MODMENU, "MOD 菜单")
		{
			this.mMods = new List<ModInfo>(ModLoader.LoadedMods);
			// 注意：不能用 [ ] 包裹前缀，LawnStoneButton.SetLabel 会把 [xxx] 当作本地化 key 解析，缺失时显示 <Missing>。
			foreach (ModInfo mod in this.mMods)
			{
				this.mModButtons.Add(this.AddRowButton(this.FormatModListLabel(mod)));
			}
			this.RebuildPages();
		}

		private string FormatModListLabel(ModInfo theMod)
		{
			if (theMod == null)
			{
				return string.Empty;
			}
			string name = string.IsNullOrEmpty(theMod.Name) ? theMod.Id : theMod.Name;
			if (!string.IsNullOrEmpty(theMod.Author))
			{
				return name + " | " + theMod.Author;
			}
			return name;
		}

		protected override int GetPreferredHeightDesign()
		{
			return 300;
		}

		/// <summary>MOD 列表（分类页）总页数。</summary>
		private int ComputeListPageCount()
		{
			// 列表项 = 各 MOD 入口按钮
			int totalEntries = this.mModButtons.Count;
			return (totalEntries + PageSize - 1) / PageSize;
		}

		protected override List<PanelPage> BuildPages()
		{
			List<PanelPage> pages = new List<PanelPage>();
			string query = this.SearchQuery;
			if (query.Length > 0)
			{
				List<ModInfo> matched = this.mMods.FindAll(delegate(ModInfo m)
				{
					return ContainsIgnoreCase(m.Id, query)
						|| ContainsIgnoreCase(m.Name, query)
						|| ContainsIgnoreCase(m.Author, query)
						|| ContainsIgnoreCase(m.Description, query);
				});
				if (matched.Count == 0)
				{
					PanelPage hit = new PanelPage();
					hit.Title = "搜索: " + query + " (0 个 MOD)";
					hit.InfoLines.Add("没有匹配的 MOD。按 Esc 或再点搜索按钮清除关键字。");
					pages.Add(hit);
					return pages;
				}
				// 搜索结果按 PageSize 拆成多页，标题带页码
				int pageCount = (matched.Count + PageSize - 1) / PageSize;
				for (int start = 0; start < matched.Count; start += PageSize)
				{
					int current = start / PageSize;
					PanelPage page = new PanelPage();
					page.Title = "搜索: " + query + " (" + (current + 1) + "/" + pageCount + ")";
					page.InfoLines.Add("匹配 " + matched.Count + " 个 MOD");
					for (int i = start; i < matched.Count && i < start + PageSize; i++)
					{
						page.Entries.Add(this.FindModButtonId(matched[i]));
					}
					pages.Add(page);
				}
				return pages;
			}

			// ---- MOD 列表页（纯分类页）：只放各 MOD 的入口按钮，
			//      不放任何单个 MOD 的具体内容；超过 PageSize 自动拆多页 ----
			if (this.mModButtons.Count == 0)
			{
				PanelPage empty = new PanelPage();
				empty.Title = "MOD 菜单";
				empty.InfoLines.Add("没有已加载的 MOD。");
				pages.Add(empty);
				return pages;
			}
			List<int> listEntries = new List<int>();
			for (int i = 0; i < this.mModButtons.Count; i++)
			{
				listEntries.Add(this.mModButtons[i].mId);
			}
			int listPageCount = this.ComputeListPageCount();
			for (int start = 0; start < listEntries.Count; start += PageSize)
			{
				int current = start / PageSize;
				PanelPage page = new PanelPage();
				page.Title = "MOD 菜单 | 选择模组 (" + (current + 1) + "/" + listPageCount + ")";
				if (current == 0)
				{
					// 全局概览（数量统计）只放在第一页，其余列表页保持纯净的分类入口
					page.InfoLines.Add(this.BuildSummaryLine());
				}
				for (int i = start; i < listEntries.Count && i < start + PageSize; i++)
				{
					page.Entries.Add(listEntries[i]);
				}
				pages.Add(page);
			}
			return pages;
		}

		private string BuildSummaryLine()
		{
			int featureCount = ModMenuRegistry.Items.Count;
			int configCount = ModConfigRegistry.Items.Count;
			return "共 " + this.mMods.Count + " 个 MOD | 功能 " + featureCount + " 项 | 配置 " + configCount + " 项";
		}

		private int FindModButtonId(ModInfo theMod)
		{
			for (int i = 0; i < this.mMods.Count; i++)
			{
				if (ReferenceEquals(this.mMods[i], theMod) || string.Equals(this.mMods[i].Id, theMod.Id, StringComparison.OrdinalIgnoreCase))
				{
					return this.mModButtons[i].mId;
				}
			}
			return this.mModButtons.Count > 0 ? this.mModButtons[0].mId : -1;
		}

		protected override void OnRowButton(int theId)
		{
			// MOD 入口按钮：打开二级界面「MOD 详情」面板（详情内容不再混入本菜单翻页，
			// 搜索状态下点击同样打开详情，搜索词保留）
			for (int i = 0; i < this.mModButtons.Count; i++)
			{
				if (this.mModButtons[i].mId == theId)
				{
					this.mApp.DoModDetailDialog(this.mMods[i].Id);
					return;
				}
			}
		}

		protected override void OnCloseDialog()
		{
			this.mApp.KillModMenuDialog();
		}
	}
}
