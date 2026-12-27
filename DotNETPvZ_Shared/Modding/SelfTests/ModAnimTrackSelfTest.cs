using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.Serialization;
using System.Text;
using Lawn;
using Sexy;
using Sexy.TodLib;

namespace Lawn.Modding
{
	internal static class ModAnimTrackSelfTest
	{
		private static Reanimation MakeAnim(params string[] names)
		{
			ReanimatorDefinition def = new ReanimatorDefinition();
			def.mFPS = 12f;
			def.mTrackCount = (short)names.Length;
			def.mTracks = new ReanimatorTrack[names.Length];
			for (int i = 0; i < names.Length; i++)
			{
				def.mTracks[i] = new ReanimatorTrack(names[i], 2);
				for (int f = 0; f < 2; f++)
				{
					ReanimatorTransform tx = new ReanimatorTransform();
					tx.mFrame = 0f; tx.mAlpha = 1f; tx.mScaleX = 1f; tx.mScaleY = 1f; tx.mSkewXCos = 1f; tx.mSkewYCos = 1f;
					def.mTracks[i].mTransforms[f] = tx;
				}
			}
			Reanimation anim = (Reanimation)FormatterServices.GetUninitializedObject(typeof(Reanimation));
			anim.mDefinition = def;
			anim.mTrackInstances = new ReanimatorTrackInstance[100];
			for (int i = 0; i < names.Length; i++) anim.mTrackInstances[i] = ReanimatorTrackInstance.GetNewReanimatorTrackInstance();
			anim.mAnimRate = 12f;
			anim.mLoopType = ReanimLoopType.REANIM_LOOP;
			anim.mColorOverride = new SexyColor(255, 255, 255);
			anim.mExtraAdditiveColor = new SexyColor(255, 255, 255);
			anim.mExtraOverlayColor = new SexyColor(255, 255, 255);
			anim.mDead = false;
			anim.mFrameCount = 2;
			anim.mRenderOrder = 0;
			return anim;
		}

		private static Zombie Carrier(Reanimation anim)
		{
			Zombie z = (Zombie)FormatterServices.GetUninitializedObject(typeof(Zombie));
			z.mBodyReanimID = anim;
			z.mBodyHealth = 270; z.mBodyMaxHealth = 270; z.mVelX = 0.1f; z.mDead = false;
			return z;
		}

		internal static bool Run(StringBuilder theReport)
		{
			int passed = 0, failed = 0;
			List<string> fails = new List<string>();
			Action<bool, string> Expect = (ok, name) => { if (ok) passed++; else { failed++; fails.Add(name); } };
			EffectSystem effects = null;
			bool ownEffects = false;
			const string owner = "anim_track_selftest";
			try
			{
				if (EffectSystem.gEffectSystem == null)
				{
					effects = new EffectSystem();
					effects.EffectSystemInitialize();
					ownEffects = true;
				}
				else effects = EffectSystem.gEffectSystem;

				Reanimation anim = MakeAnim("anim_hair", "anim_cone", "anim_arm_upper", "anim_head_idle", "anim_eye1");
				Zombie zombie = Carrier(anim);
				Reanimation plantAnim = MakeAnim("anim_idle", "anim_head_idle", "anim_blink");
				Plant plant = (Plant)FormatterServices.GetUninitializedObject(typeof(Plant));
				plant.mBodyReanimID = plantAnim; plant.mDead = false;

				Expect(ModAnimTrackApi.TrackExists(zombie, "ANIM_HAIR") && !ModAnimTrackApi.TrackExists(zombie, "missing") && !ModAnimTrackApi.TrackExists(null, "anim_hair"), "exact query case-insensitive");
				Expect(ModAnimTrackApi.IsTrackShowing(zombie, "anim_hair") && ModAnimTrackApi.GetTrackRenderGroup(zombie, "anim_hair") == 0, "initial group query");
				Expect(ModAnimTrackApi.HideTrack(zombie, "AnIm_HaIr") && !ModAnimTrackApi.IsTrackShowing(zombie, "anim_hair") && ModAnimTrackApi.GetTrackRenderGroup(zombie, "anim_hair") == -1, "hide single track");
				Expect(ModAnimTrackApi.ShowTrack(zombie, "anim_hair") && ModAnimTrackApi.GetTrackRenderGroup(zombie, "anim_hair") == 0, "show single track");
				Expect(ModAnimTrackApi.HideTrackPrefix(zombie, "anim_arm") && ModAnimTrackApi.GetTrackRenderGroup(zombie, "anim_arm_upper") == -1 && ModAnimTrackApi.GetTrackRenderGroup(zombie, "anim_cone") == 0, "prefix hide selective");
				Expect(ModAnimTrackApi.ShowTrackPrefix(zombie, "anim_") && ModAnimTrackApi.GetTrackRenderGroup(zombie, "anim_arm_upper") == 0, "prefix show all");
				Expect(ModAnimTrackApi.SetTrackRenderGroup(zombie, "anim_cone", 1) && ModAnimTrackApi.GetTrackRenderGroup(zombie, "anim_cone") == 1, "custom render group");
				Expect(ModAnimTrackApi.SetTrackRenderGroupPrefix(zombie, "anim_", 3) && ModAnimTrackApi.GetTrackRenderGroup(zombie, "anim_arm_upper") == 3, "prefix render group");
				Expect(ModAnimTrackApi.ShowOnlyTrack(zombie, "anim_arm_upper") && ModAnimTrackApi.GetTrackRenderGroup(zombie, "anim_arm_upper") == 0 && ModAnimTrackApi.GetTrackRenderGroup(zombie, "anim_hair") == -1 && ModAnimTrackApi.GetTrackRenderGroup(zombie, "anim_cone") == -1, "show only track");
				ModAnimTrackApi.ShowTrackPrefix(zombie, "anim_");

				SexyColor red = new SexyColor(250, 120, 80, 200);
				Expect(ModAnimTrackApi.SetTrackColor(zombie, "anim_arm_upper", red) && anim.mTrackInstances[2].mTrackColor.mRed == red.mRed && anim.mTrackInstances[2].mTrackColor.mGreen == red.mGreen && anim.mTrackInstances[2].mTrackColor.mAlpha == 200, "single track color");
				Expect(ModAnimTrackApi.SetColorOverride(zombie, red) && anim.mColorOverride.mGreen == red.mGreen, "color override all");
				Expect(ModAnimTrackApi.SetAnimRate(zombie, 24f) && Math.Abs(anim.mAnimRate - 24f) < 0.001f && !ModAnimTrackApi.SetAnimRate(zombie, float.NaN), "anim rate");
				Expect(ModAnimTrackApi.SetLoopType(zombie, ReanimLoopType.REANIM_PLAY_ONCE_AND_HOLD) && anim.mLoopType == ReanimLoopType.REANIM_PLAY_ONCE_AND_HOLD, "loop type");
				Expect(ModAnimTrackApi.SetTrackTruncateDisappearingFrames(zombie, "anim_cone", false) && !anim.mTrackInstances[1].mTruncateDisappearingFrames, "truncate flag");
				Expect(!ModAnimTrackApi.PlayTrackAnimation(zombie, "missing", ReanimLoopType.REANIM_LOOP) && !ModAnimTrackApi.PlayTrackAnimation(zombie, "anim_cone", ReanimLoopType.REANIM_LOOP, 0, float.NaN), "play invalid rejected");
				bool played = ModAnimTrackApi.PlayTrackAnimation(zombie, "anim_cone", ReanimLoopType.REANIM_PLAY_ONCE_AND_HOLD, 0, 20f);
				Expect(played && anim.mLoopType == ReanimLoopType.REANIM_PLAY_ONCE_AND_HOLD && Math.Abs(anim.mAnimRate - 20f) < 0.001f && anim.mLoopCount == 0, "play track animation");
				Expect(ModAnimTrackApi.SetTrackFrames(zombie, "anim_cone"), "set frames");

				// 图像：原版图集/美术表在无窗口自检时可能未加载，缺失必须 false 且不改当前覆写；空 artId 清除覆写。
				anim.mTrackInstances[1].mImageOverride = null;
				bool badImage = ModAnimTrackApi.SetTrackImageOverride(zombie, "anim_cone", "NO_SUCH_ART_OR_IMAGE_XYZ");
				Expect(!badImage && anim.mTrackInstances[1].mImageOverride == null && ModAnimTrackApi.GetTrackImageOverride(zombie, "anim_cone") == null, "missing art override degrades");
				Expect(ModAnimTrackApi.SetTrackImageOverride(zombie, "anim_cone", null) && ModAnimTrackApi.SetTrackImageOverride(zombie, "anim_cone", "") && !ModAnimTrackApi.SetTrackImageOverride(zombie, "missing", "x"), "clear override / missing track");

				// 定义级规则（直接施加）
				List<ModTrackRule> rules = new List<ModTrackRule>
				{
					new ModTrackRule { TrackName = "anim_hair", Hide = true },
					new ModTrackRule { TrackName = "anim_cone", RenderGroup = 1, HasTrackColor = true, TrackColorR = 10, TrackColorG = 200, TrackColorB = 30 },
					new ModTrackRule { TrackPrefix = "anim_eye", Hide = false }
				};
				anim.mTrackInstances[0].mRenderGroup = 0; anim.mTrackInstances[1].mRenderGroup = 0;
				ModAnimTrackApi.ApplyTrackRules(zombie, rules);
				Expect(ModAnimTrackApi.GetTrackRenderGroup(zombie, "anim_hair") == -1 && anim.mTrackInstances[1].mRenderGroup == 1 && anim.mTrackInstances[1].mTrackColor.mGreen == 200 && anim.mTrackInstances[4].mRenderGroup == 0, "declarative track rules");
				anim.mTrackInstances[0].mRenderGroup = 0; anim.mTrackInstances[1].mRenderGroup = 0; anim.mTrackInstances[4].mRenderGroup = -1;

				// 僵尸定义集成：ApplyZombieArchetype 施加 TrackRules（在 OnSpawn 前）
				int zDefId;
				int pSeedId;
				using (ModContext.Activate(new ModOwner(owner, "AnimTrackSelfTest", typeof(ModAnimTrackSelfTest).Assembly)))
				{
					zDefId = ModContentRegistry.RegisterZombieArchetype(new ModZombieArchetypeDefinition
					{
						Id = "rule_zombie", Name = "TrackRuleZombie", BaseZombieType = 0, HealthScale = 1f, SpeedScale = 1f,
						TrackRules = new List<ModTrackRule> { new ModTrackRule { TrackName = "anim_hair", Hide = true }, new ModTrackRule { TrackName = "anim_cone", RenderGroup = 1 } }
					});
					ModPlantDefinition pDef = new ModPlantDefinition { Id = "rule_plant", Name = "TrackRulePlant", VisualSeedType = 0, MaxHealth = 300, AttackInterval = 0, ProjectileType = -1, TrackRules = new List<ModTrackRule> { new ModTrackRule { TrackName = "anim_idle", Hide = true } } };
					pSeedId = ModContentRegistry.RegisterPlant(pDef);
				}
				anim.mTrackInstances[0].mRenderGroup = 0; anim.mTrackInstances[1].mRenderGroup = 0;
				Expect(ModContentRegistry.ApplyZombieArchetype(zombie, zDefId) && anim.mTrackInstances[0].mRenderGroup == -1 && anim.mTrackInstances[1].mRenderGroup == 1, "ApplyZombieArchetype track rules");
				// 模拟变形重置覆盖后重施加
				anim.mTrackInstances[0].mRenderGroup = 0; anim.mTrackInstances[1].mRenderGroup = 0;
				Expect(ModContentRegistry.ApplyZombieArchetype(zombie, zDefId) && anim.mTrackInstances[0].mRenderGroup == -1 && anim.mTrackInstances[1].mRenderGroup == 1, "reapply after transform reset");
				Plant p2 = (Plant)FormatterServices.GetUninitializedObject(typeof(Plant));
				p2.mSeedType = (SeedType)pSeedId; p2.mModEntryFormIndex = -1; p2.mModFormIndex = 0; p2.mPlantHealth = 300; p2.mPlantMaxHealth = 300; p2.mBodyReanimID = plantAnim; p2.mDead = false;
				p2.mBoard = (Board)FormatterServices.GetUninitializedObject(typeof(Board));
				ModContentRegistry.SetFormTintEnabled(false);
				try { ModContentRegistry.InitPlant(p2); }
				finally { ModContentRegistry.SetFormTintEnabled(true); }
				Expect(ModAnimTrackApi.GetTrackRenderGroup(p2, "anim_idle") == -1, "custom plant InitPlant track rules");
				// 载档恢复后重施加（私有接缝走真实方法）
				plantAnim.mTrackInstances[0].mRenderGroup = 0; anim.mTrackInstances[0].mRenderGroup = 0; anim.mTrackInstances[1].mRenderGroup = 0;
				Board fakeBoard = (Board)FormatterServices.GetUninitializedObject(typeof(Board));
				fakeBoard.mZombies = new List<Zombie> { zombie };
				fakeBoard.mPlants = new List<Plant> { p2 };
				MethodInfo applyLoaded = typeof(ModSavePersistence).GetMethod("ApplyLoadedTrackRules", BindingFlags.Static | BindingFlags.NonPublic);
				if (applyLoaded != null) applyLoaded.Invoke(null, new object[] { fakeBoard });
				Expect(applyLoaded != null && plantAnim.mTrackInstances[0].mRenderGroup == -1 && anim.mTrackInstances[0].mRenderGroup == -1 && anim.mTrackInstances[1].mRenderGroup == 1, "loaded save reapply track rules");

				// 附件：父轨挂载/脱离子 Reanimation
				Reanimation child = MakeAnim("child_body");
				Expect(!ModAnimTrackApi.AttachReanimToTrack(zombie, "missing", child) && !ModAnimTrackApi.AttachReanimToTrack(zombie, "anim_arm_upper", null), "attach invalid rejected");
				bool attached = effects != null && ModAnimTrackApi.AttachReanimToTrack(zombie, "anim_arm_upper", child, 2, 3);
				Expect(attached && anim.mTrackInstances[2].mAttachmentID != null && child.mIsAttachment, "attach child reanim to parent track");
				Expect(!ModAnimTrackApi.AttachReanimToTrack(zombie, "anim_arm_upper", child), "occupied track rejected");
				bool detachCall = ModAnimTrackApi.DetachReanimFromTrack(zombie, "anim_arm_upper");
				Expect(detachCall && anim.mTrackInstances[2].mAttachmentID == null && !child.mIsAttachment, "detach child reanim" + (detachCall ? "" : " [call false]") + (anim.mTrackInstances[2].mAttachmentID == null ? "" : " [parent still attached]") + (!child.mIsAttachment ? "" : " [child isAttachment]"));
				Expect(!ModAnimTrackApi.DetachReanimFromTrack(zombie, "anim_arm_upper"), "detach empty track false");

				// 卸载：注销定义后既有实体保持，新施加不再发生
				using (ModContext.Activate(new ModOwner(owner, "AnimTrackSelfTest", typeof(ModAnimTrackSelfTest).Assembly)))
				{
					ModContentRegistry.UnregisterPlant("rule_plant");
					ModContentRegistry.UnregisterByOwner(owner);
				}
				ModPlantDefinition unregistered = ModContentRegistry.GetPlantDefinition(pSeedId);
				Expect(anim.mTrackInstances[0].mRenderGroup == -1 && anim.mTrackInstances[1].mRenderGroup == 1 && unregistered != null && !unregistered.IsActive, "unregister keeps existing visuals / removes definition");
			}
			catch (Exception ex) { failed++; fails.Add("exception: " + ex.GetType().Name + ": " + ex.Message); try { Console.WriteLine("[AnimTrackSelfTest] " + ex); } catch { } }
			finally
			{
				try { using (ModContext.Activate(new ModOwner(owner, "AnimTrackSelfTest", typeof(ModAnimTrackSelfTest).Assembly))) { ModContentRegistry.UnregisterByOwner(owner); } } catch { }
				if (ownEffects && effects != null) { try { effects.EffectSystemDispose(); } catch { } }
			}
			string detail = fails.Count == 0 ? "（查询 / 单轨与前缀显隐 / 渲染组与ShowOnly / 图像缺省降级 / 颜色与播放控制 / 定义级规则 / 僵尸与植物施加 / 载档重施加 / 附件挂接脱离 / 卸载保持）" : " [failed: " + string.Join(", ", fails.ToArray()) + "]";
			theReport.AppendLine("动画轨道控制 API 自检: " + (failed == 0 ? "通过" : "失败！") + " (" + passed + " passed, " + failed + " failed)" + detail);
			return failed == 0;
		}
	}
}
