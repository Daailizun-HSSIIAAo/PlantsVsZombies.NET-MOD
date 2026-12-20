using System;
using System.Text;

namespace Lawn.Modding
{
	internal static class ModAlmanacVisibilitySelfTest
	{
		private const string Owner = "almanac_visibility_selftest";
		private static ModOwner Own() { return new ModOwner(Owner, Owner, typeof(ModAlmanacVisibilitySelfTest).Assembly); }

		internal static bool Run(StringBuilder theReport)
		{
			int passed = 0, failed = 0; string fail = null;
			Action<bool, string> Expect = (ok, name) => { if (ok) passed++; else { failed++; fail = (fail == null ? string.Empty : fail + ", ") + name; } };
			try
			{
				ModContentRegistry.UnregisterByOwner(Owner); ModAlmanacRegistry.UnregisterByOwner(Owner);
				using (ModContext.Activate(Own()))
				{
					int newZ = ModContentRegistry.RegisterZombieArchetype(new ModZombieArchetypeDefinition { Id = "almanac_visibility_selftest.new_zombie", Name = "新僵尸", ElitePoints = 0, Description = "普通新僵尸说明" });
					int elite = ModContentRegistry.RegisterZombieArchetype(new ModZombieArchetypeDefinition { Id = "almanac_visibility_selftest.elite_default_hidden", Name = "默认隐藏精英", ElitePoints = 1, Description = "精英自动说明" });
					int shownElite = ModContentRegistry.RegisterZombieArchetype(new ModZombieArchetypeDefinition { Id = "almanac_visibility_selftest.elite_shown", Name = "显示精英", ElitePoints = 2, Description = "展示精英说明", AlmanacVisibility = ModAlmanacVisibility.Show });
					int hiddenNew = ModContentRegistry.RegisterZombieArchetype(new ModZombieArchetypeDefinition { Id = "almanac_visibility_selftest.new_hidden", Name = "隐藏新僵尸", ElitePoints = 0, AlmanacVisibility = ModAlmanacVisibility.Hide });
					int childElite = ModContentRegistry.RegisterZombieArchetype(new ModZombieArchetypeDefinition { Id = "almanac_visibility_selftest.child_elite", Name = "子精英", ElitePoints = 0, ParentArchetypeId = "almanac_visibility_selftest.new_zombie" });
					Expect(ModAlmanacRegistry.IsZombieVisibleInAlmanac(newZ) && !ModAlmanacRegistry.IsZombieVisibleInAlmanac(elite) && ModAlmanacRegistry.IsZombieVisibleInAlmanac(shownElite) && !ModAlmanacRegistry.IsZombieVisibleInAlmanac(hiddenNew) && !ModAlmanacRegistry.IsZombieVisibleInAlmanac(childElite),
						"defaults: new zombie visible; elite/child elite hidden; explicit Show/Hide override");
					Expect(ModAlmanacRegistry.IsZombieVisibleInSeedPreview(newZ) && ModAlmanacRegistry.IsZombieVisibleInSeedPreview(hiddenNew) && !ModAlmanacRegistry.IsZombieVisibleInSeedPreview(elite) && ModAlmanacRegistry.IsZombieVisibleInSeedPreview(shownElite) && !ModAlmanacRegistry.IsZombieVisibleInSeedPreview(childElite),
						"seed preview independent from almanac: hidden new zombie still shown in preview; default hidden elite not shown; explicitly shown elite shown");
					ModZombieArchetypeDefinition hiddenNewDef = ModContentRegistry.GetZombieArchetype(hiddenNew);
					hiddenNewDef.ShowInSeedPreview = false;
					Expect(!ModAlmanacRegistry.IsZombieVisibleInSeedPreview(hiddenNewDef) && !ModAlmanacRegistry.IsZombieVisibleInAlmanac(hiddenNewDef), "ShowInSeedPreview=false explicitly hides new zombie from preview without changing almanac flag");
					hiddenNewDef.ShowInSeedPreview = true;
					Expect(ModAlmanacRegistry.IsZombieVisibleInAlmanac(newZ) && ModAlmanacRegistry.IsEliteZombieArchetype(ModContentRegistry.GetZombieArchetype(elite)) && !ModAlmanacRegistry.IsEliteZombieArchetype(ModContentRegistry.GetZombieArchetype(newZ)) && ModAlmanacRegistry.IsEliteZombieArchetype(ModContentRegistry.GetZombieArchetype(childElite)),
						"elite classification by ElitePoints>0 or ParentArchetypeId");
					Expect(ModAlmanacRegistry.GetZombieTitle(newZ) == "新僵尸" && ModAlmanacRegistry.GetZombieDescription(newZ).Contains("普通新僵尸说明") && ModAlmanacRegistry.GetZombieTitle(elite) == "默认隐藏精英" && ModAlmanacRegistry.GetZombieDescription(elite).Contains("精英自动说明") && ModAlmanacRegistry.GetZombieDescription(elite).Contains("精英点数: 1"),
						"auto-generated title/description remains available even for default-hidden elite");
					ModAlmanacEntry custom = ModAlmanacRegistry.RegisterEntry(new ModAlmanacEntry { Id = "almanac_visibility_selftest.elite_entry", Kind = "zombie", TargetContentId = "almanac_visibility_selftest.elite_shown", Title = "自写图鉴标题", Description = "自写图鉴说明" });
					ModAlmanacEntry partial = ModAlmanacRegistry.RegisterEntry(new ModAlmanacEntry { Id = "almanac_visibility_selftest.partial_entry", Kind = "zombie", TargetContentId = "almanac_visibility_selftest.new_zombie", Title = "只自写标题" });
					Expect(custom.OwnerId == Owner && ModAlmanacRegistry.GetZombieTitle(shownElite) == "自写图鉴标题" && ModAlmanacRegistry.GetZombieDescription(shownElite).Contains("自写图鉴说明")
						&& ModAlmanacRegistry.GetZombieTitle(newZ) == "只自写标题" && ModAlmanacRegistry.GetZombieDescription(newZ).Contains("普通新僵尸说明"),
						"custom almanac entry overrides auto text; empty description falls back to auto");
					// 可见性显式可调：显示默认隐藏精英、隐藏默认显示新僵尸；隐藏定义仍可保留自写/自动文案但不进入画廊过滤。
					ModZombieArchetypeDefinition eliteDef = ModContentRegistry.GetZombieArchetype(elite);
					eliteDef.AlmanacVisibility = ModAlmanacVisibility.Show;
					Expect(ModAlmanacRegistry.IsZombieVisibleInAlmanac(elite), "elite explicitly shown");
					ModAlmanacRegistry.SetZombieVisibility("almanac_visibility_selftest.new_zombie", ModAlmanacVisibility.Hide);
					Expect(!ModAlmanacRegistry.IsZombieVisibleInAlmanac(newZ) && ModAlmanacRegistry.GetZombieTitle(newZ) == "只自写标题", "new zombie explicitly hidden; text API unaffected");
					ModAlmanacRegistry.SetZombieVisibility("almanac_visibility_selftest.elite_default_hidden", ModAlmanacVisibility.Auto);
					ModAlmanacRegistry.SetZombieVisibility("almanac_visibility_selftest.child_elite", ModAlmanacVisibility.Show);
					Expect(!ModAlmanacRegistry.IsZombieVisibleInAlmanac(elite) && ModAlmanacRegistry.IsZombieVisibleInAlmanac(childElite), "SetZombieVisibility updates live definitions (Auto hides elite; child elite Show visible)");
					ModContentRegistry.UnregisterZombieArchetype("almanac_visibility_selftest.new_zombie");
					Expect(!ModAlmanacRegistry.IsZombieVisibleInAlmanac(newZ) && !ModAlmanacRegistry.IsZombieVisibleInAlmanac(0), "inactive/null definitions not visible in gallery");
				}
			}
			catch (Exception ex) { failed++; fail = "exception: " + ex.GetType().Name + ": " + ex.Message; }
			finally
			{
				try { ModContentRegistry.UnregisterByOwner(Owner); } catch { }
				try { ModAlmanacRegistry.UnregisterByOwner(Owner); } catch { }
			}
			theReport.AppendLine("图鉴可见性默认与自定义文案自检: " + (failed == 0 ? "通过" : "失败！") + " (" + passed + " passed, " + failed + " failed)" + (fail != null ? " [" + fail + "]" : "（新僵尸默认显示 / 精英及子精英默认隐藏 / Show·Hide·Auto / ElitePoints与Parent判定 / 自动标题描述 / 自写条目全量或部分覆盖 / 运行时切换可见性 / 停用不可见）"));
			return failed == 0;
		}

	}
}
