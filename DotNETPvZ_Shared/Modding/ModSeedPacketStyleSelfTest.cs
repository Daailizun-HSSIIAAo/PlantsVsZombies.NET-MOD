using System;
using System.Collections.Generic;
using System.Text;
using Lawn;
using Sexy;

namespace Lawn.Modding
{
	/// <summary>
	/// 种子包背景样式注册表的主机侧 headless 自检：注册校验、归属与查询、上下文、
	/// 卡种/谓词/优先级/后注册优先匹配、快照语义、异常隔离与清理。
	/// 实际 Graphics 绘制需运行中游戏（见示例 MOD），本自检覆盖全部可无头验证的决策逻辑。
	/// </summary>
	internal static class ModSeedPacketStyleSelfTest
	{
		private const string Owner = "packet_style_selftest";
		private const string Ns = Owner + ":";

		private static bool Throws<T>(Action theAction) where T : Exception
		{
			try
			{
				theAction();
				return false;
			}
			catch (T)
			{
				return true;
			}
			catch
			{
				return false;
			}
		}

		internal static bool Run(StringBuilder theReport)
		{
			int passed = 0, failed = 0;
			List<string> fails = new List<string>();
			Action<bool, string> Expect = delegate(bool ok, string name)
			{
				if (ok) passed++;
				else { failed++; fails.Add(name); }
			};

			try
			{
				using (ModContext.Activate(new ModOwner(Owner, "SeedPacketStyleSelfTest", typeof(ModSeedPacketStyleSelfTest).Assembly)))
				{
					// ---- 1) 注册校验 ----
					Expect(Throws<ArgumentNullException>(delegate { ModSeedPacketStyleRegistry.Register(null); }), "S01 null style rejected");
					Expect(Throws<ArgumentException>(delegate { ModSeedPacketStyleRegistry.Register(new ModSeedPacketStyle()); }), "S02 missing id rejected");
					Expect(Throws<ArgumentException>(delegate { ModSeedPacketStyleRegistry.Register(new ModSeedPacketStyle { Id = "bad" }); }), "S03 style without ArtId or Draw rejected");
					Expect(Throws<ArgumentException>(delegate { ModSeedPacketStyleRegistry.Register(new ModSeedPacketStyle { Id = "other:stolen", Draw = delegate { } }); }), "S04 foreign owner prefix rejected");
					Expect(Throws<ArgumentException>(delegate { ModSeedPacketStyleRegistry.Register(new ModSeedPacketStyle { Id = "bad", ArtId = "other:" }); }), "S05 malformed art id rejected");
					Expect(Throws<ArgumentException>(delegate { ModSeedPacketStyleRegistry.Register(new ModSeedPacketStyle { Id = "bad", Draw = delegate { }, FrameIndex = -1 }); }), "S06 negative frame rejected");
					Expect(Throws<ArgumentException>(delegate { ModSeedPacketStyleRegistry.Register(new ModSeedPacketStyle { Id = "bad", Draw = delegate { }, SeedTypes = new int[] { 0, -1 } }); }), "S07 negative seed type filter rejected");

					// ---- 2) 注册、查询与上下文 ----
					ModSeedPacketStyle wild = ModSeedPacketStyleRegistry.Register(new ModSeedPacketStyle { Id = "wild", Name = "通用背景", ArtId = "bg_wild" });
					Expect(wild.IsActive && wild.OwnerId == Owner && wild.Id == Ns + "wild" && wild.ArtId == Ns + "bg_wild", "S08 register normalizes style and local ArtId, marks active");
					Expect(ModSeedPacketStyleRegistry.GetStyle("wild") == wild && ModSeedPacketStyleRegistry.GetStyle(Ns + "wild") == wild && ModSeedPacketStyleRegistry.TryGetStyle("wild", out wild) && Array.IndexOf(ModSeedPacketStyleRegistry.GetStyles(), wild) >= 0, "S09 lookup by local/qualified id and snapshot enumeration");
					Expect(ModSeedPacketStyleRegistry.GetStyle("missing") == null && !ModSeedPacketStyleRegistry.Unregister("missing") && ModSeedPacketStyleRegistry.ResolveStyle(null) == null, "S10 missing style and null context are safe");

					ModSeedPacketContext pea = ModSeedPacketStyleRegistry.CreateContext(SeedType.SEED_PEASHOOTER, SeedType.SEED_PEASHOOTER, SeedType.SEED_NONE, 0f, 255, true, true);
					Expect(pea.PacketType == SeedType.SEED_PEASHOOTER && pea.VisualSeedType == SeedType.SEED_PEASHOOTER && pea.ImitaterType == SeedType.SEED_NONE && !pea.IsImitater && !pea.IsCustomPlant && !pea.IsUpgrade && !pea.IsPurpleCard, "S11 basic context reports packet/visual type and non-upgrade flags");
					Expect(pea.PercentDark == 0f && pea.Grayness == 255 && pea.DrawBackground && pea.DrawCostBackground && pea.Width >= Constants.SMALL_SEEDPACKET_WIDTH && pea.Height >= Constants.SMALL_SEEDPACKET_HEIGHT, "S12 context preserves darkness/grayness and reports positive card dimensions");
					ModSeedPacketContext upgraded = ModSeedPacketStyleRegistry.CreateContext(SeedType.SEED_GATLINGPEA, SeedType.SEED_GATLINGPEA, SeedType.SEED_NONE, 0.25f, 200, true, true);
					Expect(upgraded.IsPurpleCard && upgraded.IsUpgrade && upgraded.PercentDark == 0.25f && upgraded.Grayness == 200, "S13 upgraded/purple context flags and explicit preview overlay/grayness values");
					ModSeedPacketContext imitater = ModSeedPacketStyleRegistry.CreateContext(SeedType.SEED_IMITATER, SeedType.SEED_SUNFLOWER, SeedType.SEED_SUNFLOWER, 0f, 255, true, true);
					Expect(imitater.IsImitater && !imitater.IsPurpleCard && imitater.VisualSeedType == SeedType.SEED_SUNFLOWER && imitater.ImitaterType == SeedType.SEED_SUNFLOWER, "S14 Imitater context separates original packet from visual/imitated seed");
					ModSeedPacketContext noBackground = ModSeedPacketStyleRegistry.CreateContext(SeedType.SEED_PEASHOOTER, SeedType.SEED_PEASHOOTER, SeedType.SEED_NONE, 0f, 255, false, true);
					Expect(ModSeedPacketStyleRegistry.ResolveStyle(new ModSeedPacketContext()) == null && ModSeedPacketStyleRegistry.ResolveStyle(pea) == wild, "S15 drawBackground=false bypasses matching and an empty context matches nothing");

					// ---- 3) 后注册同优先级优先、卡种/谓词过滤、Imitater 按原始卡种匹配 ----
					ModSeedPacketStyle late = ModSeedPacketStyleRegistry.Register(new ModSeedPacketStyle { Id = "late_wild", Draw = delegate(ModSeedPacketCanvas c, ModSeedPacketContext x) { } });
					Expect(ModSeedPacketStyleRegistry.ResolveStyle(pea) == late, "S16 later registration wins a same-priority tie");
					Expect(ModSeedPacketStyleRegistry.Unregister("late_wild") && !late.IsActive && ModSeedPacketStyleRegistry.ResolveStyle(pea) == wild, "S17 unregister deactivates removed style and restores the next matching style");

					ModSeedPacketStyle sunflower = ModSeedPacketStyleRegistry.Register(new ModSeedPacketStyle { Id = "sunflower_gold", SeedTypes = new int[] { (int)SeedType.SEED_SUNFLOWER }, Priority = 10, Draw = delegate(ModSeedPacketCanvas c, ModSeedPacketContext x) { } });
					ModSeedPacketContext sun = ModSeedPacketStyleRegistry.CreateContext(SeedType.SEED_SUNFLOWER, SeedType.SEED_SUNFLOWER, SeedType.SEED_NONE, 0f, 255, true, true);
					Expect(ModSeedPacketStyleRegistry.ResolveStyle(sun) == sunflower && ModSeedPacketStyleRegistry.ResolveStyle(pea) == wild, "S18 SeedTypes filter matches Sunflower only; higher-priority nonmatching style never shadows wildcard");
					ModSeedPacketContext sunShroom = ModSeedPacketStyleRegistry.CreateContext(SeedType.SEED_SUNSHROOM, SeedType.SEED_SUNSHROOM, SeedType.SEED_NONE, 0f, 255, true, true);
					ModSeedPacketContext twinSun = ModSeedPacketStyleRegistry.CreateContext(SeedType.SEED_TWINSUNFLOWER, SeedType.SEED_TWINSUNFLOWER, SeedType.SEED_NONE, 0f, 255, true, true);
					Expect(sun.IsSunProducer && sunShroom.IsSunProducer && twinSun.IsSunProducer && imitater.IsSunProducer && !pea.IsSunProducer, "S18b context identifies built-in sun producers and an Imitater mimicking Sunflower");
					ModSeedPacketContext imitaterPea = ModSeedPacketStyleRegistry.CreateContext(SeedType.SEED_IMITATER, SeedType.SEED_PEASHOOTER, SeedType.SEED_PEASHOOTER, 0f, 255, true, true);
					ModSeedPacketContext imitaterPurple = ModSeedPacketStyleRegistry.CreateContext(SeedType.SEED_IMITATER, SeedType.SEED_GATLINGPEA, SeedType.SEED_GATLINGPEA, 0f, 255, true, true);
					Expect(imitaterPea.IsImitater && !imitaterPea.IsSunProducer && ModOfficialSeedPacketStyles.TryGetOfficialTheme(imitaterPea, out ModOfficialSeedPacketTheme imitaterTheme) && imitaterTheme == ModOfficialSeedPacketTheme.Blue && ModOfficialSeedPacketStyles.TryGetOfficialTheme(imitater, out ModOfficialSeedPacketTheme imitaterSunTheme) && imitaterSunTheme == ModOfficialSeedPacketTheme.Gold && ModOfficialSeedPacketStyles.TryGetOfficialTheme(imitaterPurple, out ModOfficialSeedPacketTheme imitaterPurpleTheme) && imitaterPurpleTheme == ModOfficialSeedPacketTheme.Purple, "S18c official themes support Imitater: blue ordinary, gold sun-producing, purple upgrade mimic");
					Expect(ModSeedPacketStyleRegistry.ResolveStyle(imitater) == wild, "S19 SeedTypes compares original PacketType: an Imitater card does not match the Sunflower style");

					int wallnutCalls = 0;
					ModSeedPacketStyle wallnutOnly = ModSeedPacketStyleRegistry.Register(new ModSeedPacketStyle
					{
						Id = "wallnut_pred", Priority = 5, Draw = delegate(ModSeedPacketCanvas c, ModSeedPacketContext x) { },
						Match = delegate(ModSeedPacketContext x) { wallnutCalls++; return x.PacketType == SeedType.SEED_WALLNUT; }
					});
					ModSeedPacketContext wallnut = ModSeedPacketStyleRegistry.CreateContext(SeedType.SEED_WALLNUT, SeedType.SEED_WALLNUT, SeedType.SEED_NONE, 0f, 255, true, true);
					Expect(ModSeedPacketStyleRegistry.ResolveStyle(wallnut) == wallnutOnly && wallnutCalls == 1, "S20 predicate Match selects a context-specific style");
					Expect(ModSeedPacketStyleRegistry.ResolveStyle(pea) == wild && wallnutCalls == 2, "S21 nonmatching predicate continues to lower-priority wildcard");
					int hiddenCalls = 0;
					ModSeedPacketStyle badMatch = ModSeedPacketStyleRegistry.Register(new ModSeedPacketStyle
					{
						Id = "bad_match", Priority = 100, ArtId = "bg_bad",
						Match = delegate(ModSeedPacketContext x) { hiddenCalls++; throw new InvalidOperationException("match boom"); }
					});
					ModSeedPacketStyle resolvedAfterThrow = null;
					try { resolvedAfterThrow = ModSeedPacketStyleRegistry.ResolveStyle(pea); } catch { }
					Expect(badMatch.IsActive && hiddenCalls == 1 && resolvedAfterThrow == wild, "S22 throwing predicate is logged/isolated and resolution falls back to the next style");
					Expect(ModSeedPacketStyleRegistry.Unregister("bad_match") && !badMatch.IsActive, "S23 failing style can be unregistered cleanly");

					// ---- 4) 定义字段在注册时复制为快照：ArtId/Priority/SeedTypes/Match/Draw 后续修改不改变已注册匹配 ----
					int snapshotCalls = 0;
					ModSeedPacketContext captured = null;
					ModSeedPacketStyle snapshot = ModSeedPacketStyleRegistry.Register(new ModSeedPacketStyle
					{
						Id = "snapshot_pea", Priority = 20, ArtId = "bg_snapshot", SeedTypes = new int[] { (int)SeedType.SEED_PEASHOOTER },
						Match = delegate(ModSeedPacketContext x) { snapshotCalls++; captured = x; return true; },
						Draw = delegate(ModSeedPacketCanvas c, ModSeedPacketContext x) { }
					});
					snapshot.Priority = -50;
					snapshot.SeedTypes[0] = (int)SeedType.SEED_SUNFLOWER;
					snapshot.Match = null;
					snapshot.Draw = null;
					snapshot.ArtId = "changed_after_register";
					ModSeedPacketStyle sniffed = null;
					Expect(ModSeedPacketStyleRegistry.ResolveStyle(pea) == snapshot && snapshotCalls == 1 && ReferenceEquals(captured, pea) && ModSeedPacketStyleRegistry.ResolveStyle(sun) == sunflower, "S24 registered matching snapshot ignores later field edits; predicate receives the original context");
					sniffed = ModSeedPacketStyleRegistry.GetStyle("snapshot_pea");
					Expect(sniffed == snapshot && sniffed.ArtId == "changed_after_register", "S25 lookup returns the same public definition object (live field values may be inspected)");

					// ---- 5) 覆盖、同对象换 Id 与清理 ----
					ModSeedPacketStyle firstReplacement = ModSeedPacketStyleRegistry.Register(new ModSeedPacketStyle { Id = "replace", Draw = delegate { }, Priority = 1 });
					ModSeedPacketStyle secondReplacement = ModSeedPacketStyleRegistry.Register(new ModSeedPacketStyle { Id = "replace", Draw = delegate { }, Priority = 1 });
					Expect(!firstReplacement.IsActive && secondReplacement.IsActive && ModSeedPacketStyleRegistry.GetStyle("replace") == secondReplacement, "S26 overwriting same id deactivates old definition and returns the new one");
					secondReplacement.Id = "replace_moved";
					ModSeedPacketStyle thirdReplacement = ModSeedPacketStyleRegistry.Register(secondReplacement);
					Expect(thirdReplacement == secondReplacement && secondReplacement.Id == Ns + "replace_moved" && secondReplacement.IsActive && ModSeedPacketStyleRegistry.GetStyle("replace_moved") == secondReplacement, "S27 re-registering the same object under a new local id moves its single registration");
					int removed = ModSeedPacketStyleRegistry.UnregisterByOwner(Owner);
					Expect(removed >= 4 && !wild.IsActive && !sunflower.IsActive && !wallnutOnly.IsActive && !snapshot.IsActive && !secondReplacement.IsActive && ModSeedPacketStyleRegistry.GetStyles().Length == 3 && ModSeedPacketStyleRegistry.ResolveStyle(pea) != null && ModSeedPacketStyleRegistry.ResolveStyle(pea).OwnerId == ModOfficialSeedPacketStyles.OfficialOwner && ModSeedPacketStyleRegistry.ResolveStyle(sun).Id == ModOfficialSeedPacketStyles.GoldStyleId && ModSeedPacketStyleRegistry.ResolveStyle(upgraded).Id == ModOfficialSeedPacketStyles.PurpleStyleId && ModSeedPacketStyleRegistry.ResolveStyle(imitaterPea).Id == ModOfficialSeedPacketStyles.BlueStyleId && ModSeedPacketStyleRegistry.ResolveStyle(imitater).Id == ModOfficialSeedPacketStyles.GoldStyleId, "S28 UnregisterByOwner removes MOD styles; official blue/gold fallback remains including Imitater, purple uses official violet");
					Expect(ModSeedPacketStyleRegistry.UnregisterByOwner(Owner) == 0 && !ModSeedPacketStyleRegistry.Unregister("wild"), "S29 repeated/missing unregister is a harmless no-op");
					Expect(ModSeedPacketStyleRegistry.UnregisterByOwner(ModOfficialSeedPacketStyles.OfficialOwner) == 0 && ModSeedPacketStyleRegistry.Unregister(ModOfficialSeedPacketStyles.BlueStyleId) == false && ModSeedPacketStyleRegistry.GetStyles().Length == 3, "S30 official styles are protected from MOD cleanup/unregister");
				}
			}
			catch (Exception ex)
			{
				failed++;
				fails.Add("exception: " + ex.GetType().Name + ": " + ex.Message);
			}
			finally
			{
				try { ModSeedPacketStyleRegistry.UnregisterByOwner(Owner); } catch { }
			}

			theReport.AppendLine("种子包背景样式 API 自检: " + (failed == 0 ? "通过" : "失败！") + " (" + passed + " passed, " + failed + " failed)" + (failed > 0 ? " [" + string.Join(", ", fails.ToArray()) + "]" : "（注册校验/归属/上下文/卡种与谓词/优先级/快照/异常隔离/覆盖与清理；实际 Graphics 绘制需运行中游戏）"));
			return failed == 0;
		}
	}
}
