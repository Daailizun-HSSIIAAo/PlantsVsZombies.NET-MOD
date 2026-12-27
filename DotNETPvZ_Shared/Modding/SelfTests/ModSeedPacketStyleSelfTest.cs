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
					ModSeedPacketContext explodeNut = ModSeedPacketStyleRegistry.CreateContext(SeedType.SEED_EXPLODE_O_NUT, SeedType.SEED_EXPLODE_O_NUT, SeedType.SEED_NONE, 0f, 255, true, true);
					ModSeedPacketContext giantWallnut = ModSeedPacketStyleRegistry.CreateContext(SeedType.SEED_GIANT_WALLNUT, SeedType.SEED_GIANT_WALLNUT, SeedType.SEED_NONE, 0f, 255, true, true);
					ModSeedPacketContext sprout = ModSeedPacketStyleRegistry.CreateContext(SeedType.SEED_SPROUT, SeedType.SEED_SPROUT, SeedType.SEED_NONE, 0f, 255, true, true);
					ModSeedPacketContext lefteater = ModSeedPacketStyleRegistry.CreateContext(SeedType.SEED_LEFTPEATER, SeedType.SEED_SPROUT, SeedType.SEED_NONE, 0f, 255, true, true);
					ModSeedPacketContext customSeed = ModSeedPacketStyleRegistry.CreateContext((SeedType)190002, SeedType.SEED_PEASHOOTER, SeedType.SEED_NONE, 0f, 255, true, true);
					Expect(!explodeNut.IsPurpleCard && !explodeNut.IsUpgrade && !giantWallnut.IsPurpleCard && !sprout.IsPurpleCard && !lefteater.IsPurpleCard && !customSeed.IsPurpleCard
						&& ModOfficialSeedPacketStyles.TryGetOfficialTheme(explodeNut, out ModOfficialSeedPacketTheme explodeNutTheme) && explodeNutTheme == ModOfficialSeedPacketTheme.Blue
						&& ModOfficialSeedPacketStyles.TryGetOfficialTheme(customSeed, out ModOfficialSeedPacketTheme customSeedTheme) && customSeedTheme == ModOfficialSeedPacketTheme.Blue,
						"S13b special seeds (Explode-o-nut/Giant Wallnut/Sprout/Lefteater) and custom seeds are not purple/upgrade cards; they use the blue theme");
					Expect(ModSeedPacketStyleRegistry.HasCachedPlantAvatar(SeedType.SEED_PEASHOOTER) && ModSeedPacketStyleRegistry.HasCachedPlantAvatar(SeedType.SEED_WALLNUT) && ModSeedPacketStyleRegistry.HasCachedPlantAvatar(SeedType.SEED_IMITATER)
						&& !ModSeedPacketStyleRegistry.HasCachedPlantAvatar(SeedType.SEED_EXPLODE_O_NUT) && !ModSeedPacketStyleRegistry.HasCachedPlantAvatar(SeedType.SEED_GIANT_WALLNUT) && !ModSeedPacketStyleRegistry.HasCachedPlantAvatar(SeedType.SEED_SPROUT) && !ModSeedPacketStyleRegistry.HasCachedPlantAvatar(SeedType.SEED_LEFTPEATER)
						&& !ModSeedPacketStyleRegistry.HasCachedPlantAvatar(SeedType.SEED_ZOMBIE_NORMAL),
						"S13c cached plant avatar lookup accepts PEASHOOTER..IMITATER only and never falls through to cached zombie ids for special seeds");
					ModSeedPacketContext imitaterExplode = ModSeedPacketStyleRegistry.CreateContext(SeedType.SEED_IMITATER, SeedType.SEED_EXPLODE_O_NUT, SeedType.SEED_EXPLODE_O_NUT, 0f, 255, true, true);
					Expect(imitaterExplode.IsImitater && !imitaterExplode.IsPurpleCard && ModOfficialSeedPacketStyles.TryGetOfficialTheme(imitaterExplode, out ModOfficialSeedPacketTheme imitaterExplodeTheme) && imitaterExplodeTheme == ModOfficialSeedPacketTheme.Blue,
						"S13d an Imitater mimicking Explode-o-nut uses the blue theme, not purple");
					ModSeedPacketStyleRegistry.ModSeedPacketAvatarPlan explodePlan, giantPlan, leftPlan, sproutPlan, imitaterExplodePlan, zombiePlan, peaPlan;
					ModSeedPacketContext zombieSeed = ModSeedPacketStyleRegistry.CreateContext(SeedType.SEED_ZOMBIE_NORMAL, SeedType.SEED_ZOMBIE_NORMAL, SeedType.SEED_NONE, 0f, 255, true, true);
					Expect(ModSeedPacketStyleRegistry.TryGetAvatarPlan(pea, out peaPlan) && peaPlan.SourceSeedType == SeedType.SEED_PEASHOOTER && !peaPlan.FlipX && !peaPlan.IsMarigold && peaPlan.Scale == 1f && peaPlan.TintG == 255
						&& ModSeedPacketStyleRegistry.TryGetAvatarPlan(explodeNut, out explodePlan) && explodePlan.SourceSeedType == SeedType.SEED_WALLNUT && explodePlan.TintR == 255 && explodePlan.TintG == 64 && explodePlan.TintB == 64 && !explodePlan.FlipX && explodePlan.Scale == 1f && !explodePlan.IsMarigold
						&& ModSeedPacketStyleRegistry.TryGetAvatarPlan(giantWallnut, out giantPlan) && giantPlan.SourceSeedType == SeedType.SEED_WALLNUT && giantPlan.Scale == 2f && giantPlan.TintG == 255
						&& ModSeedPacketStyleRegistry.TryGetAvatarPlan(lefteater, out leftPlan) && leftPlan.SourceSeedType == SeedType.SEED_REPEATER && leftPlan.FlipX && leftPlan.Scale == 1f
						&& ModSeedPacketStyleRegistry.TryGetAvatarPlan(sprout, out sproutPlan) && sproutPlan.IsMarigold
						&& ModSeedPacketStyleRegistry.TryGetAvatarPlan(imitaterExplode, out imitaterExplodePlan) && imitaterExplodePlan.SourceSeedType == SeedType.SEED_WALLNUT && imitaterExplodePlan.TintG == 64
						&& !ModSeedPacketStyleRegistry.TryGetAvatarPlan(zombieSeed, out zombiePlan),
						"S13e special seed avatars are composed live from base cached art (Explode-o-nut wallnut tinted 255/64/64, Giant Wallnut wallnut x2, Lefteater flipped repeater, Sprout marigold) and unsupported visuals fall back");
					ModSeedPacketContext customExplode = ModSeedPacketStyleRegistry.CreateContext((SeedType)190002, SeedType.SEED_EXPLODE_O_NUT, SeedType.SEED_NONE, 0f, 255, true, true);
					ModSeedPacketContext customLeft = ModSeedPacketStyleRegistry.CreateContext((SeedType)190003, SeedType.SEED_LEFTPEATER, SeedType.SEED_NONE, 0f, 255, true, true);
					ModSeedPacketContext customImitaterExplode = ModSeedPacketStyleRegistry.CreateContext(SeedType.SEED_IMITATER, SeedType.SEED_EXPLODE_O_NUT, (SeedType)190002, 0f, 255, true, true);
					ModSeedPacketStyleRegistry.ModSeedPacketAvatarPlan customExplodePlan, customLeftPlan, customImitaterExplodePlan;
					Expect(ModSeedPacketStyleRegistry.TryGetAvatarPlan(customExplode, out customExplodePlan) && customExplodePlan.SourceSeedType == SeedType.SEED_WALLNUT && customExplodePlan.TintG == 64 && !customExplodePlan.FlipX
						&& ModSeedPacketStyleRegistry.TryGetAvatarPlan(customLeft, out customLeftPlan) && customLeftPlan.SourceSeedType == SeedType.SEED_REPEATER && customLeftPlan.FlipX
						&& ModSeedPacketStyleRegistry.TryGetAvatarPlan(customImitaterExplode, out customImitaterExplodePlan) && customImitaterExplodePlan.SourceSeedType == SeedType.SEED_WALLNUT && customImitaterExplodePlan.TintG == 64,
						"S13f custom MOD plants reusing special visual seeds inherit the same live avatar composition, including Imitater mimicking them");
					ModPlantDefinition rulePlantDef = new ModPlantDefinition
					{
						Id = "avatar_rule_plant", Name = "AvatarRulePlant", VisualSeedType = (int)SeedType.SEED_PEASHOOTER, MaxHealth = 300,
						AvatarRule = new ModPlantAvatarRule { SourceVisualSeed = (int)SeedType.SEED_SUNFLOWER, TintR = 200, TintG = 150, TintB = 100, FlipX = true, Scale = 1.5f }
					};
					int ruleSeed = ModContentRegistry.RegisterPlant(rulePlantDef);
					ModSeedPacketContext ruleCtx = ModSeedPacketStyleRegistry.CreateContext((SeedType)ruleSeed, SeedType.SEED_PEASHOOTER, SeedType.SEED_NONE, 0f, 255, true, true);
					ModSeedPacketStyleRegistry.ModSeedPacketAvatarPlan rulePlan;
					ModPlantFormDefinition formWithTint = new ModPlantFormDefinition { Name = "Warm" }; formWithTint.TintR = 255; formWithTint.TintG = 220; formWithTint.TintB = 120;
					ModPlantFormDefinition formWithRule = new ModPlantFormDefinition { Name = "Stone", TintR = 128, TintG = 128, TintB = 255, AvatarRule = new ModPlantAvatarRule { SourceVisualSeed = (int)SeedType.SEED_WALLNUT, TintR = 255, TintG = 128, TintB = 128, Scale = 2f } };
					ModContentRegistry.RegisterPlantForms(ruleSeed, formWithTint, formWithRule);
					ModSeedPacketContext ruleFormTintCtx = ModSeedPacketStyleRegistry.CreateContext((SeedType)ruleSeed, SeedType.SEED_PEASHOOTER, SeedType.SEED_NONE, 0f, 255, true, true, 1);
					ModSeedPacketContext ruleFormRuleCtx = ModSeedPacketStyleRegistry.CreateContext((SeedType)ruleSeed, SeedType.SEED_PEASHOOTER, SeedType.SEED_NONE, 0f, 255, true, true, 2);
					ModSeedPacketContext ruleImitaterCtx = ModSeedPacketStyleRegistry.CreateContext(SeedType.SEED_IMITATER, SeedType.SEED_PEASHOOTER, (SeedType)ruleSeed, 0f, 255, true, true, 1);
					ModSeedPacketStyleRegistry.ModSeedPacketAvatarPlan ruleFormTintPlan, ruleFormRulePlan, ruleImitaterPlan;
					Expect(ModSeedPacketStyleRegistry.TryGetAvatarPlan(ruleCtx, out rulePlan) && rulePlan.SourceSeedType == SeedType.SEED_SUNFLOWER && rulePlan.TintR == 200 && rulePlan.TintG == 150 && rulePlan.TintB == 100 && rulePlan.FlipX && rulePlan.Scale == 1.5f && !rulePlan.IsMarigold
						&& ModSeedPacketStyleRegistry.TryGetAvatarPlan(ruleFormTintCtx, out ruleFormTintPlan) && ruleFormTintPlan.SourceSeedType == SeedType.SEED_SUNFLOWER && ruleFormTintPlan.TintR == 255 && ruleFormTintPlan.TintG == 220 && ruleFormTintPlan.TintB == 120 && ruleFormTintPlan.FlipX && ruleFormTintPlan.Scale == 1.5f
						&& ModSeedPacketStyleRegistry.TryGetAvatarPlan(ruleFormRuleCtx, out ruleFormRulePlan) && ruleFormRulePlan.SourceSeedType == SeedType.SEED_WALLNUT && ruleFormRulePlan.TintR == 255 && ruleFormRulePlan.TintG == 128 && ruleFormRulePlan.TintB == 128 && !ruleFormRulePlan.FlipX && ruleFormRulePlan.Scale == 2f
						&& ModSeedPacketStyleRegistry.TryGetAvatarPlan(ruleImitaterCtx, out ruleImitaterPlan) && ruleImitaterPlan.SourceSeedType == SeedType.SEED_SUNFLOWER && ruleImitaterPlan.TintG == 220,
						"S13g new plants and forms define live avatar rules (plant rule SourceVisualSeed/tint/flip/scale, form without rule applies its Tint, form rule overrides base art, Imitater follows the mimicked plant)");
					ModPlantDefinition plainFormDef = new ModPlantDefinition { Id = "plain_form_plant", Name = "PlainFormPlant", VisualSeedType = (int)SeedType.SEED_REPEATER, MaxHealth = 300 };
					int plainFormSeed = ModContentRegistry.RegisterPlant(plainFormDef);
					ModPlantFormDefinition plainForm = new ModPlantFormDefinition { Name = "Frost", TintR = 150, TintG = 210, TintB = 255 };
					ModContentRegistry.RegisterPlantForms(plainFormSeed, plainForm);
					ModSeedPacketContext plainFormCtx = ModSeedPacketStyleRegistry.CreateContext((SeedType)plainFormSeed, SeedType.SEED_REPEATER, SeedType.SEED_NONE, 0f, 255, true, true, 1);
					ModSeedPacketStyleRegistry.ModSeedPacketAvatarPlan plainFormPlan;
					Expect(ModSeedPacketStyleRegistry.TryGetAvatarPlan(plainFormCtx, out plainFormPlan) && plainFormPlan.SourceSeedType == SeedType.SEED_REPEATER && plainFormPlan.TintR == 150 && plainFormPlan.TintG == 210 && plainFormPlan.TintB == 255 && !plainFormPlan.FlipX && plainFormPlan.Scale == 1f,
						"S13h a new multi-form plant without any avatar rule composes its form avatar from the cached visual art tinted by the form Tint");
					Expect(Throws<ArgumentException>(delegate { ModContentRegistry.RegisterPlant(new ModPlantDefinition { Id = "bad_avatar_plant", Name = "BadAvatar", VisualSeedType = 0, AvatarRule = new ModPlantAvatarRule { SourceVisualSeed = 99 } }); })
						&& Throws<ArgumentException>(delegate { ModContentRegistry.RegisterPlantForms(ruleSeed, new ModPlantFormDefinition { Name = "BadFormAvatar", AvatarRule = new ModPlantAvatarRule { Scale = 0f } }); }),
						"S13i avatar rules validate SourceVisualSeed (-1/0..48) and positive Scale at registration");
					ModPlantDefinition artPlantDef = new ModPlantDefinition
					{
						Id = "custom_art_avatar_plant", Name = "CustomArtAvatar", VisualSeedType = ModEmptyType.Value, MaxHealth = 300,
						AvatarRule = new ModPlantAvatarRule { ArtId = "plant_card_art", ArtFrame = 2, TintR = 180, TintG = 220, TintB = 255, FlipX = true, Scale = 1.25f }
					};
					int artSeed = ModContentRegistry.RegisterPlant(artPlantDef);
					ModContentRegistry.RegisterPlantForms(artSeed,
						new ModPlantFormDefinition { Name = "BaseArtForm" },
						new ModPlantFormDefinition { Name = "OwnArtForm", TintR = 255, TintG = 128, TintB = 128, AvatarRule = new ModPlantAvatarRule { ArtId = "form_card_art", ArtFrame = 1, Scale = 0.8f } });
					ModSeedPacketContext artCtx = ModSeedPacketStyleRegistry.CreateContext((SeedType)artSeed, SeedType.SEED_NONE, SeedType.SEED_NONE, 0f, 255, true, true);
					ModSeedPacketContext artBaseFormCtx = ModSeedPacketStyleRegistry.CreateContext((SeedType)artSeed, SeedType.SEED_NONE, SeedType.SEED_NONE, 0f, 255, true, true, 1);
					ModSeedPacketContext artOwnFormCtx = ModSeedPacketStyleRegistry.CreateContext((SeedType)artSeed, SeedType.SEED_NONE, SeedType.SEED_NONE, 0f, 255, true, true, 2);
					ModSeedPacketContext artImitaterCtx = ModSeedPacketStyleRegistry.CreateContext(SeedType.SEED_IMITATER, SeedType.SEED_NONE, (SeedType)artSeed, 0f, 255, true, true);
					ModSeedPacketStyleRegistry.ModSeedPacketAvatarPlan artPlan, artBaseFormPlan, artOwnFormPlan, artImitaterPlan;
					Expect(ModSeedPacketStyleRegistry.TryGetAvatarPlan(artCtx, out artPlan) && artPlan.CustomArtId == "plant_card_art" && artPlan.CustomArtOwner == Owner && artPlan.CustomArtFrame == 2 && artPlan.TintR == 180 && artPlan.TintG == 220 && artPlan.TintB == 255 && artPlan.FlipX && artPlan.Scale == 1.25f && !artPlan.IsMarigold
						&& ModSeedPacketStyleRegistry.TryGetAvatarPlan(artBaseFormCtx, out artBaseFormPlan) && artBaseFormPlan.CustomArtId == "plant_card_art" && artBaseFormPlan.CustomArtFrame == 2
						&& ModSeedPacketStyleRegistry.TryGetAvatarPlan(artOwnFormCtx, out artOwnFormPlan) && artOwnFormPlan.CustomArtId == "form_card_art" && artOwnFormPlan.CustomArtFrame == 1 && artOwnFormPlan.Scale == 0.8f && artOwnFormPlan.TintG == 255
						&& ModSeedPacketStyleRegistry.TryGetAvatarPlan(artImitaterCtx, out artImitaterPlan) && artImitaterPlan.CustomArtId == "plant_card_art" && artImitaterPlan.CustomArtFrame == 2,
						"S13j fully custom plants (VisualSeedType = empty) and forms can use MOD art as the live card avatar via AvatarRule.ArtId/ArtFrame, including Imitater copying them");
					Expect(Throws<ArgumentException>(delegate { ModContentRegistry.RegisterPlant(new ModPlantDefinition { Id = "bad_art_avatar_plant", Name = "BadArtAvatar", VisualSeedType = ModEmptyType.Value, AvatarRule = new ModPlantAvatarRule { ArtId = "bad art" } }); })
						&& Throws<ArgumentException>(delegate { ModContentRegistry.RegisterPlant(new ModPlantDefinition { Id = "blank_art_avatar_plant", Name = "BlankArtAvatar", VisualSeedType = ModEmptyType.Value, AvatarRule = new ModPlantAvatarRule { ArtId = "   " } }); })
						&& Throws<ArgumentException>(delegate { ModContentRegistry.RegisterPlantForms(artSeed, new ModPlantFormDefinition { Name = "BadArtFrame", AvatarRule = new ModPlantAvatarRule { ArtFrame = -1 } }); })
						&& Throws<ArgumentException>(delegate { ModContentRegistry.RegisterPlantForms(artSeed, new ModPlantFormDefinition { Name = "BadArtRule", AvatarRule = new ModPlantAvatarRule { ArtId = "x", SourceVisualSeed = 99 } }); }),
						"S13k avatar art rules validate ArtId (non-blank, no whitespace/control chars), ArtFrame (>= 0) and the other rule fields at registration");
					ModPlantDefinition animPlantDef = new ModPlantDefinition
					{
						Id = "anim_snapshot_plant", Name = "AnimSnapshot", VisualSeedType = ModEmptyType.Value, MaxHealth = 300,
						Animations = new List<ModEntityAnimationBinding> { new ModEntityAnimationBinding { ReanimationId = "custom_flower", PlayTrack = "anim_idle" } }
					};
					int animSeed = ModContentRegistry.RegisterPlant(animPlantDef);
					ModPlantDefinition explicitAnimDef = new ModPlantDefinition
					{
						Id = "explicit_anim_plant", Name = "ExplicitAnim", VisualSeedType = ModEmptyType.Value, MaxHealth = 300,
						AvatarRule = new ModPlantAvatarRule { AnimationId = "REANIM_PEASHOOTER", AnimationTrack = "anim_idle", AnimationTime = 0.25f, Scale = 1.1f },
						Animations = new List<ModEntityAnimationBinding> { new ModEntityAnimationBinding { ReanimationId = "custom_flower" } }
					};
					int explicitAnimSeed = ModContentRegistry.RegisterPlant(explicitAnimDef);
					ModPlantDefinition noSnapshotDef = new ModPlantDefinition
					{
						Id = "no_snapshot_plant", Name = "NoSnapshot", VisualSeedType = (int)SeedType.SEED_REPEATER, MaxHealth = 300,
						AvatarRule = new ModPlantAvatarRule { DisableAnimationSnapshot = true },
						Animations = new List<ModEntityAnimationBinding> { new ModEntityAnimationBinding { ReanimationId = "REANIM_PEASHOOTER" } }
					};
					int noSnapshotSeed = ModContentRegistry.RegisterPlant(noSnapshotDef);
					ModSeedPacketContext animCtx = ModSeedPacketStyleRegistry.CreateContext((SeedType)animSeed, SeedType.SEED_NONE, SeedType.SEED_NONE, 0f, 255, true, true);
					ModSeedPacketContext animImitaterCtx = ModSeedPacketStyleRegistry.CreateContext(SeedType.SEED_IMITATER, SeedType.SEED_NONE, (SeedType)animSeed, 0f, 255, true, true);
					ModSeedPacketContext explicitAnimCtx = ModSeedPacketStyleRegistry.CreateContext((SeedType)explicitAnimSeed, SeedType.SEED_NONE, SeedType.SEED_NONE, 0f, 255, true, true);
					ModSeedPacketContext noSnapshotCtx = ModSeedPacketStyleRegistry.CreateContext((SeedType)noSnapshotSeed, SeedType.SEED_REPEATER, SeedType.SEED_NONE, 0f, 255, true, true);
					ModSeedPacketStyleRegistry.ModSeedPacketAvatarPlan animPlan, animImitaterPlan, explicitAnimPlan, noSnapshotPlan;
					Expect(ModSeedPacketStyleRegistry.TryGetAvatarPlan(animCtx, out animPlan) && animPlan.SnapshotAnimationId == "custom_flower" && animPlan.SnapshotAnimationOwner == Owner && animPlan.SnapshotAnimationTrack == "anim_idle" && animPlan.SnapshotAnimationTime == 0f && animPlan.SnapshotAnimationId != null
						&& ModSeedPacketStyleRegistry.TryGetAvatarPlan(animImitaterCtx, out animImitaterPlan) && animImitaterPlan.SnapshotAnimationId == "custom_flower" && animImitaterPlan.SnapshotAnimationTrack == "anim_idle"
						&& ModSeedPacketStyleRegistry.TryGetAvatarPlan(explicitAnimCtx, out explicitAnimPlan) && explicitAnimPlan.SnapshotAnimationId == "REANIM_PEASHOOTER" && explicitAnimPlan.SnapshotAnimationTrack == "anim_idle" && explicitAnimPlan.SnapshotAnimationTime == 0.25f && explicitAnimPlan.Scale == 1.1f
						&& ModSeedPacketStyleRegistry.TryGetAvatarPlan(noSnapshotCtx, out noSnapshotPlan) && noSnapshotPlan.SnapshotAnimationId == null && noSnapshotPlan.SourceSeedType == SeedType.SEED_REPEATER,
						"S13l plants whose body is replaced by a custom animation automatically use an animation snapshot avatar (custom reanim owner/track, explicit AnimationId precedence, Imitater follows, DisableAnimationSnapshot falls back to cached art)");
					Expect(Throws<ArgumentException>(delegate { ModContentRegistry.RegisterPlant(new ModPlantDefinition { Id = "bad_anim_avatar_plant", Name = "BadAnimAvatar", VisualSeedType = ModEmptyType.Value, AvatarRule = new ModPlantAvatarRule { AnimationId = "bad anim" } }); })
						&& Throws<ArgumentException>(delegate { ModContentRegistry.RegisterPlant(new ModPlantDefinition { Id = "neg_time_avatar_plant", Name = "NegTime", VisualSeedType = ModEmptyType.Value, AvatarRule = new ModPlantAvatarRule { AnimationTime = -0.5f } }); })
						&& Throws<ArgumentException>(delegate { ModContentRegistry.RegisterPlantForms(animSeed, new ModPlantFormDefinition { Name = "NaNTimer", AvatarRule = new ModPlantAvatarRule { AnimationTime = float.NaN } }); }),
						"S13m animation avatar rules validate AnimationId (no whitespace/control chars) and AnimationTime (>= 0, finite) at registration");
					ModContentRegistry.UnregisterPlant("anim_snapshot_plant");
					ModContentRegistry.UnregisterPlant("explicit_anim_plant");
					ModContentRegistry.UnregisterPlant("no_snapshot_plant");
					ModContentRegistry.UnregisterPlant("custom_art_avatar_plant");
					ModContentRegistry.UnregisterPlant("avatar_rule_plant");
					ModContentRegistry.UnregisterPlant("plain_form_plant");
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
					Expect(removed >= 4 && !wild.IsActive && !sunflower.IsActive && !wallnutOnly.IsActive && !snapshot.IsActive && !secondReplacement.IsActive && ModSeedPacketStyleRegistry.GetStyles().Length == 3 && ModSeedPacketStyleRegistry.ResolveStyle(pea) != null && ModSeedPacketStyleRegistry.ResolveStyle(pea).OwnerId == ModOfficialSeedPacketStyles.OfficialOwner && ModSeedPacketStyleRegistry.ResolveStyle(sun).Id == ModOfficialSeedPacketStyles.GoldStyleId && ModSeedPacketStyleRegistry.ResolveStyle(upgraded).Id == ModOfficialSeedPacketStyles.PurpleStyleId && ModSeedPacketStyleRegistry.ResolveStyle(imitaterPea).Id == ModOfficialSeedPacketStyles.BlueStyleId && ModSeedPacketStyleRegistry.ResolveStyle(explodeNut).Id == ModOfficialSeedPacketStyles.BlueStyleId && ModSeedPacketStyleRegistry.ResolveStyle(imitaterExplode).Id == ModOfficialSeedPacketStyles.BlueStyleId && ModSeedPacketStyleRegistry.ResolveStyle(imitater).Id == ModOfficialSeedPacketStyles.GoldStyleId, "S28 UnregisterByOwner removes MOD styles; official blue/gold fallback remains including Imitater and special seeds, purple uses official violet");
					Expect(ModSeedPacketStyleRegistry.UnregisterByOwner(Owner) == 0 && !ModSeedPacketStyleRegistry.Unregister("wild"), "S29 repeated/missing unregister is a harmless no-op");
					Expect(ModSeedPacketStyleRegistry.UnregisterByOwner(ModOfficialSeedPacketStyles.OfficialOwner) == 0 && ModSeedPacketStyleRegistry.Unregister(ModOfficialSeedPacketStyles.BlueStyleId) == false && ModSeedPacketStyleRegistry.GetStyles().Length == 3, "S30 official styles are protected from MOD cleanup/unregister");

					// ---- 6) 投手类卡槽头像左移（避开右下角阳光弧形边框） ----
					int[] catapults = new int[] { (int)SeedType.SEED_CABBAGEPULT, (int)SeedType.SEED_KERNELPULT, (int)SeedType.SEED_MELONPULT, (int)SeedType.SEED_WINTERMELON };
					bool allCatapultsShifted = true;
					for (int i = 0; i < catapults.Length; i++)
					{
						SeedType s = (SeedType)catapults[i];
						ModSeedPacketContext c = ModSeedPacketStyleRegistry.CreateContext(s, s, SeedType.SEED_NONE, 0f, 255, true, true);
						if (ModSeedPacketStyleRegistry.GetAvatarShiftX(c, 81, 81) != 15) allCatapultsShifted = false;
					}
					Expect(allCatapultsShifted, "S31 catapult seed packets shift avatar 15px left at 81px base width");
					ModSeedPacketContext imitaterCatapult = ModSeedPacketStyleRegistry.CreateContext(SeedType.SEED_IMITATER, SeedType.SEED_MELONPULT, SeedType.SEED_MELONPULT, 0f, 255, true, true);
					ModSeedPacketContext peaCtx = ModSeedPacketStyleRegistry.CreateContext(SeedType.SEED_PEASHOOTER, SeedType.SEED_PEASHOOTER, SeedType.SEED_NONE, 0f, 255, true, true);
					Expect(ModSeedPacketStyleRegistry.GetAvatarShiftX(imitaterCatapult, 81, 81) == 15
						&& ModSeedPacketStyleRegistry.GetAvatarShiftX(peaCtx, 81, 81) == 0
						&& ModSeedPacketStyleRegistry.GetAvatarShiftX(null, 81, 81) == 0, "S31b imitater of catapult shifts too; non-catapult and null context stay centered");
					Expect(ModSeedPacketStyleRegistry.GetAvatarShiftX(peaCtx, 0, 81) == 0
						&& ModSeedPacketStyleRegistry.GetAvatarShiftX(imitaterCatapult, 162, 81) == 30
						&& ModSeedPacketStyleRegistry.GetAvatarShiftX(imitaterCatapult, 40, 81) == 7
						&& ModSeedPacketStyleRegistry.GetAvatarShiftX(imitaterCatapult, 40, 20) == 8, "S31c avatar shift scales with card width and is capped at one fifth of the card");

					// ---- 7) 关卡内/选卡时卡槽一页 10 张 + 等比缩放不压翻页条 ----
					// headless 自检不经过 Constants.Load，临时装配 480x800 基准常量并在 finally 恢复，避免影响其它自检。
					int oldCardW = Constants.SMALL_SEEDPACKET_WIDTH, oldCardH = Constants.SMALL_SEEDPACKET_HEIGHT;
					float oldS = Constants.S, oldIS = Constants.IS;
					try
					{
						Constants.S = 0.8f;
						Constants.IS = 1.25f;
						Constants.SMALL_SEEDPACKET_WIDTH = 81;
						Constants.SMALL_SEEDPACKET_HEIGHT = 52;
						int pitch10 = Lawn.SeedBank.ComputeCardPitch(10, 480);
						float scale10 = Lawn.SeedBank.ComputeCardScale(10, 480);
						int bottomLimit = 480 - (int)Constants.InvertAndScale(24f) - (int)Constants.InvertAndScale(2f);
						int lastCardBottom = 9 * pitch10 + (int)Math.Round(Constants.SMALL_SEEDPACKET_HEIGHT * scale10);
						Expect(Lawn.SeedBank.ModSeedSlotPageSize == 10
							&& pitch10 > 0 && scale10 > 0f && scale10 < 1f && lastCardBottom <= bottomLimit
							&& Lawn.SeedBank.ComputeCardPitch(7, 480) == Constants.SMALL_SEEDPACKET_HEIGHT + (int)Constants.InvertAndScale(8f),
							"S32 seed bank fits 10 scaled cards per page above the pager footer while keeping vanilla 7-card spacing");
						TRect costFull = SeedPacket.ComputeCostSlotRect(0f, 0f, 1f, 1f);
						TRect costScaled = SeedPacket.ComputeCostSlotRect(0f, 0f, scale10, scale10);
						int cardW = (int)Math.Round(Constants.SMALL_SEEDPACKET_WIDTH * scale10);
						int cardH = (int)Math.Round(Constants.SMALL_SEEDPACKET_HEIGHT * scale10);
						float ux = Constants.SMALL_SEEDPACKET_WIDTH / 81f, uy = Constants.SMALL_SEEDPACKET_HEIGHT / 52f;
						Expect(costFull.mX == 45 && costFull.mY == 28 && costFull.mWidth == 35 && costFull.mHeight == 22
							&& Math.Abs(costScaled.mX - 45f * ux * scale10) <= 1
							&& Math.Abs(costScaled.mY - 28f * uy * scale10) <= 1
							&& Math.Abs(costScaled.mWidth - 35f * ux * scale10) <= 1
							&& Math.Abs(costScaled.mHeight - 22f * uy * scale10) <= 1
							&& costScaled.mX + costScaled.mWidth <= cardW + 1
							&& costScaled.mY + costScaled.mHeight <= cardH + 1,
							"S33 sun cost tab and number scale together with the card (offset, size, inside card bounds)");

						// S34 冷却暗化遮罩与卡面经过 Graphics.DrawImage 最终缩放后完全重合（回归：FillRect 预乘 uiScale 导致 scale² 双重缩小）。
						bool cooldownMatches = true;
						float[] scales = { 1f, scale10, 0.6f };
						float[] darks = { 0.15f, 0.5f, 0.83f, 1f };
						foreach (float s in scales)
						{
							// 与 Graphics.PrepareRectsForClipping 在 SetScale(s, s, 0, 0) 下的计算一致
							int cardScreenW = (int)(Constants.SMALL_SEEDPACKET_WIDTH * s);
							foreach (float p in darks)
							{
								TRect logical = SeedPacket.ComputeCooldownLogicalRect(3f, 11f, p);
								int screenX = logical.mX; // mTransX 同为卡面与遮罩的偏移，且 mScaleOrig=0 时坐标不再缩放
								int screenY = logical.mY;
								int screenW = (int)(logical.mWidth * s);
								int screenH = (int)(logical.mHeight * s);
								int expectedH = (int)(Constants.SMALL_SEEDPACKET_HEIGHT * p * s);
								if (screenX != 3 || screenY != 11 || screenW != cardScreenW) cooldownMatches = false;
								if (Math.Abs(screenH - expectedH) > (int)Math.Ceiling(2f * s) + 1) cooldownMatches = false;
								if (screenW > (int)(Constants.SMALL_SEEDPACKET_WIDTH * s)) cooldownMatches = false;
							}
						}
						// 旧错误写法（预乘 s 再交给 DrawImage）在 s<1 时宽度必然小于卡面，确保本测试能抓住该回归
						TRect buggyLogical = SeedPacket.ComputeCooldownLogicalRect(0f, 0f, 0.5f);
						int buggyDoubleScaledW = (int)((int)Math.Round(buggyLogical.mWidth * scale10) * scale10);
						Expect(cooldownMatches && scale10 < 1f && buggyDoubleScaledW < (int)(Constants.SMALL_SEEDPACKET_WIDTH * scale10),
							"S34 cooldown overlay FillRect args scale once through DrawImage to overlap card exactly (no s^2 shrink)");
					}
					finally
					{
						Constants.SMALL_SEEDPACKET_WIDTH = oldCardW;
						Constants.SMALL_SEEDPACKET_HEIGHT = oldCardH;
						Constants.S = oldS;
						Constants.IS = oldIS;
					}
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

			theReport.AppendLine("种子包背景样式 API 自检: " + (failed == 0 ? "通过" : "失败！") + " (" + passed + " passed, " + failed + " failed)" + (failed > 0 ? " [" + string.Join(", ", fails.ToArray()) + "]" : "（注册校验/归属/上下文/卡种与谓词/优先级/快照/异常隔离/覆盖与清理/特殊种子分类与头像合成配方/投手头像左移/每页 10 槽缩放布局、右下角阳光区同步缩放与冷却遮罩单次缩放对齐；实际 Graphics 绘制需运行中游戏）"));
			return failed == 0;
		}
	}
}
