using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.Serialization;
using System.Text;
using Lawn;

namespace Lawn.Modding
{
	internal static class ModAwardSelfTest
	{
		internal static bool Run(StringBuilder theReport)
		{
			int passed = 0, failed = 0;
			string error = null, step = "init";
			try
			{
				using (ModContext.Activate(new ModOwner("award_selftest", "AwardSelfTest", typeof(ModAwardSelfTest).Assembly)))
				{
					ModAwardRegistry.ClearByOwner("award_selftest");
					ModAwardUnlockApi.ClearByOwner("award_selftest");
					ModAwardRegistry.ClearPending();

					bool drew = false;
					Action<ModDrawContext, ModUIRect> draw = delegate(ModDrawContext d, ModUIRect r) { drew = true; };
					string idOther = ModAwardRegistry.Register(new ModAwardSpec { Id = "other_high", Title = "其他高优先", Description = "其他描述", Category = ModAwardCategory.Other, Priority = 999, Draw = draw });
					string idForm = ModAwardRegistry.Register(new ModAwardSpec { Id = "form", Title = "新形态", Description = "形态描述", Category = ModAwardCategory.NewPlantForm, Priority = 1, Draw = draw });
					string idPlant = ModAwardRegistry.Register(new ModAwardSpec { Id = "plant", Title = "新植物", Description = "植物描述", Category = ModAwardCategory.NewPlant, Priority = 1, Draw = draw });
					string idSpecial = ModAwardRegistry.Register(new ModAwardSpec { Id = "special", Title = "车钥匙", Description = "特殊物品描述", Category = ModAwardCategory.SpecialItem, Priority = 1, Draw = draw });
					string idOtherLow = ModAwardRegistry.Submit(new ModAwardSpec { Id = "other_low", Title = "其他低优先", Description = "一次性描述", Category = ModAwardCategory.Other, Priority = 1, Draw = draw });
					string idUnavailable = ModAwardRegistry.Register(new ModAwardSpec { Id = "hidden", Title = "不可用", Description = "不展示", Category = ModAwardCategory.SpecialItem, Priority = 999, IsAvailable = delegate { return false; }, Draw = draw });

					ModAwardPage[] pages = ModAwardRegistry.CollectPages();
					bool idsOk = idSpecial == "award_selftest:special" && idOther == "award_selftest:other_high"
						&& idForm == "award_selftest:form" && idPlant == "award_selftest:plant" && idOtherLow == "award_selftest:other_low";
					bool orderOk = pages.Length == 5 && pages[0].Id == idSpecial && pages[1].Id == idPlant
						&& pages[2].Id == idForm && pages[3].Id == idOther && pages[4].Id == idOtherLow;
					bool payloadOk = pages.Length == 5 && pages[0].Description == "特殊物品描述" && pages[4].Description == "一次性描述" && pages[0].OwnerId == "award_selftest";
					if (idsOk && orderOk && payloadOk) passed++; else failed++;
					pages[0].Draw(null, default(ModUIRect));
					if (drew) passed++; else failed++;

					// 一次性提交展示后消费，常驻注册保留；IsAvailable=false 的不出现。
					int pendingBefore = ModAwardRegistry.PendingCount;
					ModAwardRegistry.ClearPending();
					ModAwardPage[] afterClear = ModAwardRegistry.CollectPages();
					if (pendingBefore >= 1 && ModAwardRegistry.PendingCount == 0 && afterClear.Length == 4
						&& Array.FindIndex(afterClear, delegate(ModAwardPage p) { return p.Id == idUnavailable; }) < 0) passed++; else failed++;

					if (ModAwardRegistry.Unregister(idSpecial) && ModAwardRegistry.CollectPages().Length == 3) passed++; else failed++;

					// 解锁机制：默认按关解锁（通过 level 3 关后，mLevel=4 才解锁）；完全自定义判定与回调。
					step = "unlock_setup";
					LawnApp app = (LawnApp)FormatterServices.GetUninitializedObject(typeof(LawnApp));
					PlayerInfo info = (PlayerInfo)FormatterServices.GetUninitializedObject(typeof(PlayerInfo));
					info.SetLevel(3);
					// 直接写回无头 LawnApp 的 _playerInfo，避免 setter 触发音频/音量初始化。
					FieldInfo playerField = typeof(LawnApp).GetField("_playerInfo", BindingFlags.Instance | BindingFlags.NonPublic);
					if (playerField != null) playerField.SetValue(app, info);
					string unlockByLevel = ModAwardUnlockApi.UnlockByLevel("form_by_level", 3, "新形态", "通过第 3 关解锁", draw, ModAwardCategory.NewPlantForm);
					bool customUnlocked = false, customFired = false;
					string customUnlock = ModAwardUnlockApi.Register(new ModAwardUnlockSpec
					{
						Id = "custom_form", Category = ModAwardCategory.NewPlant, Title = "自定义植物", Description = "完全自定义解锁",
						IsUnlocked = delegate(object a) { return a == app && customUnlocked; },
						OnUnlocked = delegate(object a) { customFired = (a == app); }, Draw = draw
					});
					step = "unlock_before";
					if (!ModAwardUnlockApi.IsUnlocked(unlockByLevel, app) && !ModAwardUnlockApi.IsUnlocked(customUnlock, app)) passed++; else failed++;
					info.SetLevel(4);
					customUnlocked = true;
					step = "unlock_after";
					ModAwardUnlockSpec[] newly = ModAwardUnlockApi.CollectNewlyUnlocked(app, 3, true);
					bool byLevelNewly = Array.FindIndex(newly, delegate(ModAwardUnlockSpec s) { return s.NamespacedId == unlockByLevel; }) >= 0;
					bool customNewly = Array.FindIndex(newly, delegate(ModAwardUnlockSpec s) { return s.NamespacedId == customUnlock; }) >= 0;
					if (ModAwardUnlockApi.IsUnlocked(unlockByLevel, app) && byLevelNewly && customNewly) passed++; else failed++;
					if (!customFired) passed++; else failed++; // CollectNewlyUnlocked 只收集，不执行回调；回调由 AwardScreen 触发

					// 奖励界面翻页箭头命中与索引切换（不依赖 Graphics 上下文）。
					step = "award_arrows";
					AwardScreen award = (AwardScreen)FormatterServices.GetUninitializedObject(typeof(AwardScreen));
					award.mAwardPages = new List<ModAwardPage>(pages);
					award.mAwardPageIndex = 0;
					ModUIRect prev = ModAwardPageRect(award, true), next = ModAwardPageRect(award, false);
					award.MouseUp(prev.X + prev.Width / 2, prev.Y + prev.Height / 2, 1);
					bool prevClamped = award.mAwardPageIndex == 0;
					award.MouseUp(next.X + next.Width / 2, next.Y + next.Height / 2, 1);
					bool nextOk = award.mAwardPageIndex == 1;
					award.MouseUp(prev.X + prev.Width / 2, prev.Y + prev.Height / 2, 1);
					bool backOk = award.mAwardPageIndex == 0;
					if (prevClamped && nextOk && backOk) passed++; else failed++;

					ModAwardRegistry.ClearByOwner("award_selftest");
					ModAwardUnlockApi.ClearByOwner("award_selftest");
					ModAwardRegistry.ClearPending();
				}
			}
			catch (Exception ex)
			{
				failed++; error = step + ": " + ex.Message;
			}
			bool ok = failed == 0;
			theReport.AppendLine("可翻页奖励界面 API 自检: " + (ok ? "通过" : "失败！") + " (" + passed + " passed, " + failed + " failed)" + (error != null ? " [" + error + "]" : "（注册提交/首页优先级排序/绘制与文本回调/解锁自定义与按关便捷/箭头翻页）"));
			return ok;
		}

		private static ModUIRect ModAwardPageRect(AwardScreen theAward, bool thePrev)
		{
			// 与 AwardScreen.AwardPrevArrowRect / AwardNextArrowRect 一致（逻辑坐标 800x480）。
			return thePrev ? new ModUIRect(56, 188, 44, 70) : new ModUIRect(700, 188, 44, 70);
		}
	}
}
