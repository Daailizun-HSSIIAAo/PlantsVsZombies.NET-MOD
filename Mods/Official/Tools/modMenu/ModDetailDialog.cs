// ============================================================================
// ModDetailDialog —— 原版风格 MOD 详情面板（游戏侧，二级界面）
//
// 入口：「MOD 菜单」列表页/搜索结果中点击某个 MOD 入口按钮
//       （LawnApp.DoModDetailDialog(modId)）——MOD 内容的唯一入口路径。
// 两级界面解耦：MOD 菜单（一级）只负责分类列表与翻页；每个 MOD 的具体内容
// 在这个独立面板里呈现，面板内包含概览/配置/功能三段及可选的自定义子页条目（仍属于同一 MOD 的二级界面，不跨 MOD）：
//   * 概览页：版本 / ID / 作者、简介、依赖（加载状态）、联动（含说明）；
//     说明文本放在固定高度区域内按可容纳的行数绘制，不拆成多页按钮，也不响应滚轮；当前 MaxVisibleInfoLines 覆写为 int.MaxValue，触摸滚动判定不会触发，超出可见行数的内容不会显示；
//   * 配置段：该 MOD 登记的配置项（ModConfigRegistry），按钮前缀 (设)，需要作弊模式时额外带 (需作弊)，
//     点击即切换/循环并持久化到 Mods/<modId>/mod_config.ini；
//   * 功能段：该 MOD 登记的功能项（ModMenuRegistry），前缀 (内)/(全) 区分
//     游戏内 / 全局功能（需要作弊模式时同样带 (需作弊)），点击执行回调（异常隔离）。
// 配置段与功能段无内容时不生成页面（概览页始终生成，状态为空时给出提示占位）；本面板还会列出该 MOD 注册的自定义子页条目；单 MOD 内容无需过滤，本面板不显示搜索按钮（ShowSearchButton=false）。
// ============================================================================
using System;
using System.Collections.Generic;
using System.Text;
using Lawn.Modding;
using Sexy;
using Sexy.TodLib;

namespace Lawn
{
	internal class ModDetailDialog : ModPanelDialog
	{
		/// <summary>面板设计宽度（与 LawnApp.DoModDetailDialog 中 InvertAndScale(500f) 对应）。</summary>
		private const int DesignDialogWidth = 500;
		private const int DesignContentWidth = DesignDialogWidth - 34 * 2;
		private int ScaledContentWidth
		{
			get
			{
				int margin = (int)Constants.InvertAndScale(34f);
				int width = this.mWidth > 0 ? this.mWidth : (int)Constants.InvertAndScale(DesignDialogWidth);
				return Math.Max(80, width - margin * 2);
			}
		}
		private const int MaxInfoLines = 5;

		private readonly ModInfo mMod;
		private readonly List<ModInfo> mMods;
		private readonly List<ModConfigItem> mConfigItems = new List<ModConfigItem>();
		private readonly List<ModMenuItem> mFeatureItems = new List<ModMenuItem>();
		private readonly Dictionary<int, ModConfigItem> mConfigButtons = new Dictionary<int, ModConfigItem>();
		private readonly Dictionary<int, ModMenuItem> mFeatureButtons = new Dictionary<int, ModMenuItem>();
		private readonly List<ModMenuPage> mPageItems = new List<ModMenuPage>();
		private readonly Dictionary<int, ModMenuPage> mPageButtons = new Dictionary<int, ModMenuPage>();
		private readonly string mModTitle;

		public ModDetailDialog(LawnApp theApp, ModInfo theMod)
			: base(theApp, (int)Dialogs.DIALOG_MODDETAIL, "MOD 详情")
		{
			this.mMod = theMod;
			this.mMods = new List<ModInfo>(ModLoader.LoadedMods);
			this.mModTitle = string.IsNullOrEmpty(theMod.Name) ? theMod.Id : theMod.Name;
			// 收集该 MOD 登记的配置项与功能项（按 OwnerId 归属）
			foreach (ModConfigItem item in ModConfigRegistry.Items)
			{
				if (string.Equals(item.OwnerId, theMod.Id, StringComparison.OrdinalIgnoreCase))
				{
					this.mConfigItems.Add(item);
				}
			}
			foreach (ModMenuItem item in ModMenuRegistry.Items)
			{
				if (string.Equals(item.OwnerId, theMod.Id, StringComparison.OrdinalIgnoreCase))
				{
					this.mFeatureItems.Add(item);
				}
			}
			// 注意：不能用 [ ] 包裹前缀，LawnStoneButton.SetLabel 会把 [xxx] 当作本地化 key 解析，缺失时显示 <Missing>。
			foreach (ModConfigItem item in this.mConfigItems)
			{
				LawnStoneButton btn = this.AddRowButton(this.FormatConfigLabel(item));
				this.mConfigButtons.Add(btn.mId, item);
			}
			foreach (ModMenuItem item in this.mFeatureItems)
			{
				LawnStoneButton btn = this.AddRowButton(this.FormatFeatureLabel(item));
				this.mFeatureButtons.Add(btn.mId, item);
			}
			foreach (ModMenuPage page in ModMenuRegistry.GetPages(theMod.Id))
			{
				this.mPageItems.Add(page);
				LawnStoneButton btn = this.AddRowButton("(页) " + (page.Spec.Title ?? page.Id));
				this.mPageButtons.Add(btn.mId, page);
			}
			this.RebuildPages();
		}

		/// <summary>详情面板无需搜索：单个 MOD 的内容，不存在过滤需求。</summary>
		protected override bool ShowSearchButton
		{
			get { return false; }
		}

		/// <summary>详情概览返回 int.MaxValue 作为可见行数上限；实际可见行数仍由面板高度决定，不强制拆页，也不会启用触摸滚动，超出可见行数的说明不会被绘制。</summary>
		protected override int MaxVisibleInfoLines
		{
			get { return int.MaxValue; }
		}

		private string FormatConfigLabel(ModConfigItem theItem)
		{
			return "(设)" + (theItem.RequiresCheatMode ? "(需作弊) " : " ") + theItem.DisplayText;
		}

		private string FormatFeatureLabel(ModMenuItem theItem)
		{
			string prefix = theItem.Scope == ModMenuScope.InGame ? "(内) " : "(全) ";
			if (theItem.RequiresCheatMode) prefix += "(需作弊) ";
			return prefix + (theItem.Label ?? theItem.Id);
		}

		protected override List<PanelPage> BuildPages()
		{
			List<PanelPage> pages = new List<PanelPage>();

			// ---- 概览段：版本 / 作者 / 简介 / 依赖 / 联动；说明文本按面板高度可容纳的行数显示，不截断单行也不拆成多页（超出可见行数的部分当前不会显示） ----
			List<string> overviewLines = new List<string>();
			StringBuilder meta = new StringBuilder();
			meta.Append("版本 v").Append(this.mMod.Version ?? "0.0.0");
			meta.Append("  |  ID: ").Append(this.mMod.Id);
			meta.Append("  |  作者: ").Append(string.IsNullOrEmpty(this.mMod.Author) ? "未知" : this.mMod.Author);
			overviewLines.AddRange(this.WrapText(meta.ToString(), ScaledContentWidth, 0));
			if (!string.IsNullOrEmpty(this.mMod.Description))
			{
				overviewLines.AddRange(this.WrapText("简介: " + this.mMod.Description, ScaledContentWidth, 0));
			}
			if (this.mMod.Dependencies != null && this.mMod.Dependencies.Count > 0)
			{
				List<string> depLines = new List<string>();
				foreach (string depId in this.mMod.Dependencies)
				{
					ModInfo dep = this.FindLoadedMod(depId);
					depLines.Add(dep != null ? this.LinkLabel(dep) + "（已加载）" : depId + "（未加载）");
				}
				overviewLines.AddRange(this.WrapText("依赖: " + string.Join("、", depLines.ToArray()), ScaledContentWidth, 0));
			}
			if (this.mMod.Interactions != null && this.mMod.Interactions.Count > 0)
			{
				List<string> linkLines = new List<string>();
				foreach (ModLinkInfo link in this.mMod.Interactions)
				{
					ModInfo target = this.FindLoadedMod(link.ModId);
					string name = target != null ? this.LinkLabel(target) : link.ModId + "（未加载）";
					if (!string.IsNullOrEmpty(link.Description)) name += " - " + link.Description;
					linkLines.Add(name);
				}
				overviewLines.AddRange(this.WrapText("联动: " + string.Join("；", linkLines.ToArray()), ScaledContentWidth, 0));
			}
			if (this.mConfigItems.Count == 0 && this.mFeatureItems.Count == 0 && this.mPageItems.Count == 0)
			{
				overviewLines.Add("该 MOD 暂无配置项与功能项。");
			}
			if (overviewLines.Count == 0) overviewLines.Add("暂无说明。");
			PanelPage info = new PanelPage();
			info.Title = this.mModTitle;
			info.InfoLines.AddRange(overviewLines);
			pages.Add(info);

			// ---- 配置段：该 MOD 的配置项（超过 PageSize 项自动拆页）----
			int configPageCount = (this.mConfigItems.Count + PageSize - 1) / PageSize;
			for (int start = 0; start < this.mConfigItems.Count; start += PageSize)
			{
				int current = start / PageSize;
				PanelPage page = new PanelPage();
				page.Title = this.mModTitle + " | 配置 (" + (current + 1) + "/" + configPageCount + ")";
				page.InfoLines.Add("配置项共 " + this.mConfigItems.Count + " 项，点击切换并自动保存");
				for (int i = start; i < this.mConfigItems.Count && i < start + PageSize; i++)
				{
					page.Entries.Add(this.FindConfigButtonId(this.mConfigItems[i]));
				}
				pages.Add(page);
			}

			// ---- 功能段：该 MOD 的功能项（超过 PageSize 项自动拆页）----
			int featurePageCount = (this.mFeatureItems.Count + PageSize - 1) / PageSize;
			for (int start = 0; start < this.mFeatureItems.Count; start += PageSize)
			{
				int current = start / PageSize;
				PanelPage page = new PanelPage();
				page.Title = this.mModTitle + " | 功能 (" + (current + 1) + "/" + featurePageCount + ")";
				page.InfoLines.Add("功能项共 " + this.mFeatureItems.Count + " 项，点击执行");
				for (int i = start; i < this.mFeatureItems.Count && i < start + PageSize; i++)
				{
					page.Entries.Add(this.FindFeatureButtonId(this.mFeatureItems[i]));
				}
				pages.Add(page);
			}
			return pages;
		}

		private int FindConfigButtonId(ModConfigItem theItem)
		{
			foreach (KeyValuePair<int, ModConfigItem> kv in this.mConfigButtons)
			{
				if (ReferenceEquals(kv.Value, theItem))
				{
					return kv.Key;
				}
			}
			return -1;
		}

		private int FindFeatureButtonId(ModMenuItem theItem)
		{
			foreach (KeyValuePair<int, ModMenuItem> kv in this.mFeatureButtons)
			{
				if (ReferenceEquals(kv.Value, theItem))
				{
					return kv.Key;
				}
			}
			return -1;
		}

		private string LinkLabel(ModInfo theMod)
		{
			return string.IsNullOrEmpty(theMod.Name) ? theMod.Id : theMod.Name;
		}

		private ModInfo FindLoadedMod(string theModId)
		{
			if (string.IsNullOrEmpty(theModId))
			{
				return null;
			}
			foreach (ModInfo mod in this.mMods)
			{
				if (string.Equals(mod.Id, theModId, StringComparison.OrdinalIgnoreCase))
				{
					return mod;
				}
			}
			return null;
		}

		protected override void OnRowButton(int theId)
		{
			// 配置项：切换/循环并持久化（按钮标签实时刷新）
			ModConfigItem configItem;
			if (this.mConfigButtons.TryGetValue(theId, out configItem))
			{
				if (configItem.RequiresCheatMode && !ModMenuRegistry.IsCheatModeEnabled())
				{
					this.SetStatus("需要先在原版选项中勾选作弊模式");
					return;
				}
				try
				{
					configItem.Activate();
					LawnStoneButton btn = this.FindRowButton(theId);
					if (btn != null)
					{
						btn.mLabel = this.FormatConfigLabel(configItem);
					}
					this.SetStatus("已切换：" + configItem.Label + " → " + configItem.ValueText);
				}
				catch (Exception ex)
				{
					this.SetStatus("配置失败：" + ex.Message);
					Console.WriteLine("[ModDetail] config activate exception isolated: " + ex);
				}
				this.MarkDirty();
				return;
			}
			// 功能项：执行回调（异常隔离）
			ModMenuItem featureItem;
			if (this.mFeatureButtons.TryGetValue(theId, out featureItem))
			{
				if (featureItem.RequiresCheatMode && !ModMenuRegistry.IsCheatModeEnabled())
				{
					this.SetStatus("需要先在原版选项中勾选作弊模式");
					try { this.mApp.PlaySample(Resources.SOUND_BUZZER); } catch { }
					return;
				}
				try
				{
					object oldBoard = this.mApp.mBoard;
					object oldChooser = this.mApp.mSeedChooserScreen;
					GameScenes oldScene = this.mApp.mGameScene;
					if (featureItem.Callback != null)
					{
						// 回调期间恢复该功能项所属 MOD 的 Owner 作用域，避免回调内动态注册/归属读取落到 unknown。
						using (ModContext.Activate(new ModOwner(featureItem.OwnerId, featureItem.OwnerName, null)))
						{
							featureItem.Callback();
						}
					}
					// 功能项可能启动关卡/切换场景：此时必须关闭 MOD 详情（及主菜单）模态框，避免遮挡/抢占新场景的选卡界面导致卡槽与卡包不显示。
					if (!object.ReferenceEquals(oldBoard, this.mApp.mBoard) || !object.ReferenceEquals(oldChooser, this.mApp.mSeedChooserScreen) || oldScene != this.mApp.mGameScene)
					{
						try { this.mApp.KillModDetailDialog(); } catch { }
						try { this.mApp.KillModMenuDialog(); } catch { }
						return;
					}
					this.SetStatus("已执行：" + featureItem.Label);
				}
				catch (Exception ex)
				{
					this.SetStatus("执行失败：" + ex.Message);
					Console.WriteLine("[ModDetail] feature callback exception isolated: " + ex);
				}
				this.MarkDirty();
			}
			ModMenuPage page;
			if (this.mPageButtons.TryGetValue(theId, out page))
			{
				if (page.Spec.RequiresCheatMode && !ModMenuRegistry.IsCheatModeEnabled()) { this.SetStatus("需要先在原版选项中勾选作弊模式"); try { this.mApp.PlaySample(Resources.SOUND_BUZZER); } catch { } return; }
				try
				{
					this.mApp.KillModDetailDialog();
					ModUIApi.RunInOwnerScope(page.OwnerId, delegate { page.Spec.OnOpen(page); });
				}
				catch (Exception ex) { Console.WriteLine("[ModDetail] page callback exception isolated: " + ex.Message); }
			}
		}

		protected override void OnCloseDialog()
		{
			this.mApp.KillModDetailDialog();
		}
	}
}
