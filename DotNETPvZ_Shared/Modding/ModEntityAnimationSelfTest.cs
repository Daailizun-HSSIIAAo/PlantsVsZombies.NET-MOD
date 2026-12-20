using System;
using System.Collections.Generic;
using System.Runtime.Serialization;
using System.Text;
using Lawn;
using Sexy;
using Sexy.TodLib;

namespace Lawn.Modding
{
	internal static class ModEntityAnimationSelfTest
	{
		private const string Owner = "entity_anim_selftest";

		private static Reanimation MakeAnim(params string[] names)
		{
			ReanimatorDefinition def = new ReanimatorDefinition();
			def.mFPS = 12f; def.mTrackCount = (short)names.Length; def.mTracks = new ReanimatorTrack[names.Length];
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
			anim.mDefinition = def; anim.mTrackInstances = new ReanimatorTrackInstance[100];
			for (int i = 0; i < names.Length; i++) anim.mTrackInstances[i] = ReanimatorTrackInstance.GetNewReanimatorTrackInstance();
			anim.mAnimRate = 12f; anim.mLoopType = ReanimLoopType.REANIM_LOOP; anim.mColorOverride = new SexyColor(255, 255, 255);
			anim.mExtraAdditiveColor = new SexyColor(255, 255, 255); anim.mExtraOverlayColor = new SexyColor(255, 255, 255);
			anim.mDead = false; anim.mFrameCount = 2; anim.mRenderOrder = 0;
			return anim;
		}

		private static Zombie Carrier(Reanimation anim)
		{
			Zombie z = (Zombie)FormatterServices.GetUninitializedObject(typeof(Zombie));
			z.mBodyReanimID = anim; z.mBodyHealth = 270; z.mBodyMaxHealth = 270; z.mVelX = 0.1f; z.mDead = false;
			z.mModArmorHead = null; z.mModArmorHand = null;
			return z;
		}

		private static bool HasTrack(Reanimation anim, string name)
		{
			if (anim == null || anim.mDefinition == null || anim.mDefinition.mTracks == null) return false;
			for (int i = 0; i < Math.Min((int)anim.mDefinition.mTrackCount, anim.mDefinition.mTracks.Length); i++)
				if (string.Equals(anim.mDefinition.mTracks[i].mName, name, StringComparison.OrdinalIgnoreCase)) return true;
			return false;
		}

		private static bool HasAttachment(Reanimation parent, string track, string def, out Reanimation child)
		{
			child = null;
			if (parent == null || parent.mDefinition == null || parent.mDefinition.mTracks == null) return false;
			int count = Math.Min((int)parent.mDefinition.mTrackCount, parent.mDefinition.mTracks.Length);
			for (int i = 0; i < count; i++)
			{
				if (!string.Equals(parent.mDefinition.mTracks[i].mName, track, StringComparison.OrdinalIgnoreCase)) continue;
				ReanimatorTrackInstance ti = parent.mTrackInstances[i];
				if (ti == null || ti.mAttachmentID == null) return false;
				child = GlobalMembersAttachment.FindReanimAttachment(ti.mAttachmentID);
				return child != null && HasTrack(child, def);
			}
			return false;
		}

		internal static bool Run(StringBuilder theReport)
		{
			int passed = 0, failed = 0; List<string> fails = new List<string>();
			Action<bool, string> Expect = (ok, name) => { if (ok) passed++; else { failed++; fails.Add(name); } };
			EffectSystem effects = null; bool ownEffects = false;
			try
			{
				if (EffectSystem.gEffectSystem == null)
				{
					effects = new EffectSystem(); effects.EffectSystemInitialize(); ownEffects = true;
				}
				else effects = EffectSystem.gEffectSystem;

				const string bodyJson = @"{""id"":""hero_body"",""fps"":15,""tracks"":[
					{""name"":""anim_idle"",""frames"":[{""x"":0,""duration"":0.1},{""x"":2,""duration"":0.1}]},
					{""name"":""anim_head_socket"",""frames"":[{""x"":0,""y"":-20,""duration"":0.1},{""x"":1,""y"":-21,""duration"":0.1}]}]}";
				const string headJson = @"{""id"":""hero_head"",""fps"":18,""tracks"":[
					{""name"":""anim_idle"",""frames"":[{""x"":5,""y"":-3,""duration"":0.1},{""x"":6,""y"":-3,""duration"":0.1}]},
					{""name"":""anim_shooting"",""frames"":[{""x"":5,""y"":-3,""duration"":0.1},{""x"":5,""y"":-9,""duration"":0.1}]}]}";
				const string walkJson = @"{""id"":""walk_body"",""fps"":12,""tracks"":[
					{""name"":""anim_idle"",""frames"":[{""x"":0,""duration"":0.1},{""x"":1,""duration"":0.1}]},
					{""name"":""anim_walk2"",""frames"":[{""x"":0,""duration"":0.1},{""x"":4,""duration"":0.1}]},
					{""name"":""_ground"",""frames"":[{""x"":0,""duration"":0.1},{""x"":10,""duration"":0.1}]},
					{""name"":""anim_cone"",""frames"":[{""x"":0,""duration"":0.1}]},
					{""name"":""anim_bucket"",""frames"":[{""x"":0,""duration"":0.1}]},
					{""name"":""zombie_butter"",""frames"":[{""x"":0,""duration"":0.1}]}]}";
				using (ModContext.Activate(new ModOwner(Owner, "EntityAnimSelfTest", typeof(ModEntityAnimationSelfTest).Assembly)))
				{
					ModReanimRegistry.RegisterReanimFromJson(bodyJson);
					ModReanimRegistry.RegisterReanimFromJson(headJson);
					ModReanimRegistry.RegisterReanimFromJson(walkJson);
				}
				string bodyId = Owner + ":hero_body";
				string headId = Owner + ":hero_head";
				ModReanimDefinition gotBody, gotHead;
				Expect(ModReanimRegistry.TryGetReanimById(bodyId, out gotBody) && gotBody != null && ModReanimRegistry.TryGetReanimById(headId, out gotHead) && gotHead != null, "custom reanim definitions registered");
				ReanimatorDefinition bodyEng, headEng; ReanimationType bodyOrig, headOrig; long bodyTok, headTok; string bodyCanon, headCanon; ModReanimRegistry.Entry bodyEntry, headEntry;
				bool resolvedBody = ModEntityAnimationApi.TryResolveAnimation(bodyId, null, out bodyEng, out bodyOrig, out bodyTok, out bodyCanon, out bodyEntry);
				bool resolvedHead = ModEntityAnimationApi.TryResolveAnimation(headId, null, out headEng, out headOrig, out headTok, out headCanon, out headEntry);
				Expect(resolvedBody && resolvedHead && bodyEng != null && headEng != null && bodyEng.mFPS > 0f && headEng.mFPS > 0f, "custom reanim definitions resolve with native FPS");
				Expect(ModAnimTrackApi.GetAnimationTrackNames(bodyId).Length == 2 && ModAnimTrackApi.GetAnimationTrackNames("entity_anim_selftest:hero_head").Length == 2 && ModAnimTrackApi.GetAnimationTrackNames("missing_reanim").Length == 0, "query registered custom reanim track names");

				// 运行时 API：替换僵尸主体 + 在自定义主体轨道上挂接自定义头部
				Reanimation zAnim = MakeAnim("anim_walk", "anim_eat");
				Zombie zombie = Carrier(zAnim);
				Expect(ModEntityAnimationApi.SetBodyAnimation(zombie, bodyId, "anim_idle") && ReferenceEquals(zombie.mBodyReanimID, zAnim) && HasTrack(zAnim, "anim_head_socket") && !HasTrack(zAnim, "anim_walk")
					&& zAnim.mLoopType == ReanimLoopType.REANIM_LOOP && Math.Abs(zAnim.mAnimRate - bodyEng.mFPS) < 0.001f, "SetBodyAnimation replaces zombie body in place with custom definition and native FPS");
				string[] names = ModAnimTrackApi.GetTrackNames(zombie);
				Expect(Array.IndexOf(names, "anim_idle") >= 0 && Array.IndexOf(names, "anim_head_socket") >= 0, "GetTrackNames lists replaced body tracks");
				Expect(ModEntityAnimationApi.AttachAnimation(zombie, "anim_head_socket", headId, dx: 3, dy: -4, playTrack: "anim_idle", scaleX: -1f, scaleY: 1f, rotationDegrees: 11.46f) && zAnim.mTrackInstances[1].mAttachmentID != null, "AttachAnimation attaches custom head with offset/mirror/rotation transform");
				Reanimation attachedHead;
				Expect(HasAttachment(zAnim, "anim_head_socket", "anim_idle", out attachedHead) && attachedHead != null && Math.Abs(attachedHead.mAnimRate - headEng.mFPS) < 0.001f, "attached custom head is alive and uses its own native FPS");
				Expect(ModEntityAnimationApi.AttachmentTrackExists(zombie, "anim_head_socket", "anim_shooting") && !ModEntityAnimationApi.AttachmentTrackExists(zombie, "anim_head_socket", "missing_track")
					&& Array.IndexOf(ModEntityAnimationApi.GetAttachmentTrackNames(zombie, "anim_head_socket"), "anim_shooting") >= 0, "attachment track query finds attach-layer animation tracks");
				Expect(ModEntityAnimationApi.PlayAttachmentAnimation(zombie, "anim_head_socket", "anim_shooting", ReanimLoopType.REANIM_PLAY_ONCE_AND_HOLD, 20, 35f)
					&& attachedHead.mLoopType == ReanimLoopType.REANIM_PLAY_ONCE_AND_HOLD && Math.Abs(attachedHead.mAnimRate - 35f) < 0.001f
					&& ModEntityAnimationApi.PlayAttachmentAnimation(zombie, "anim_head_socket", "anim_idle", ReanimLoopType.REANIM_LOOP, 20, 12f)
					&& attachedHead.mLoopType == ReanimLoopType.REANIM_LOOP && Math.Abs(attachedHead.mAnimRate - 12f) < 0.001f
					&& !ModEntityAnimationApi.PlayAttachmentAnimation(zombie, "anim_head_socket", "missing_track"), "PlayAttachmentAnimation plays throw layer and restores idle on attached original/custom head only");
				Expect(ModAnimTrackApi.PlayTrackAnimation(zombie, "anim_idle", ReanimLoopType.REANIM_LOOP, 0, 21f) && Math.Abs(zAnim.mAnimRate - 21f) < 0.001f && ModAnimTrackApi.SetColorOverride(zombie, new SexyColor(180, 220, 255)) && zAnim.mColorOverride.mBlue == 255, "existing track APIs operate on custom body/attachments");
				Expect(!ModEntityAnimationApi.AttachAnimation(zombie, "missing_socket", headId) && !ModEntityAnimationApi.AttachAnimation(zombie, "anim_head_socket", "entity_anim_selftest:missing") && !ModEntityAnimationApi.SetBodyAnimation(zombie, "missing_reanim"), "invalid custom track/id rejected safely");

				// 运行时 API：植物主体替换 + 自定义头部附件
				Plant plant = (Plant)FormatterServices.GetUninitializedObject(typeof(Plant));
				plant.mBodyReanimID = MakeAnim("anim_idle", "anim_blink"); plant.mDead = false;
				List<ModEntityAnimationBinding> plantBindings = new List<ModEntityAnimationBinding>
				{
					new ModEntityAnimationBinding { ReanimationId = bodyId, PlayTrack = "anim_idle" },
					new ModEntityAnimationBinding { ParentTrack = "anim_head_socket", ReanimationId = headId, OffsetX = 2, OffsetY = -6, PlayTrack = "anim_idle" }
				};
				Expect(ModEntityAnimationApi.ApplyBindings(plant, plantBindings, Owner) && HasTrack(plant.mBodyReanimID, "anim_head_socket") && HasAttachment(plant.mBodyReanimID, "anim_head_socket", "anim_idle", out attachedHead), "ApplyBindings replaces plant body and attaches custom head");

				// 定义级：新增僵尸 / 新增植物声明 Animations，由 ApplyZombieArchetype / InitPlant 自动施加
				int parentId, childId, plantSeed;
				using (ModContext.Activate(new ModOwner(Owner, "EntityAnimSelfTest", typeof(ModEntityAnimationSelfTest).Assembly)))
				{
					List<ModEntityAnimationBinding> defBindings = new List<ModEntityAnimationBinding>
					{
						new ModEntityAnimationBinding { ReanimationId = "hero_body", PlayTrack = "anim_idle" },
						new ModEntityAnimationBinding { ParentTrack = "anim_head_socket", ReanimationId = "hero_head", OffsetX = 1, OffsetY = -2, PlayTrack = "anim_idle", LoopType = ReanimLoopType.REANIM_LOOP }
					};
					parentId = ModContentRegistry.RegisterZombieArchetype(new ModZombieArchetypeDefinition { Id = "anim_parent", Name = "CustomBodyZombie", BaseZombieType = 0, ElitePoints = 0, HealthScale = 1f, SpeedScale = 1f, Animations = defBindings });
					childId = ModContentRegistry.RegisterZombieArchetype(new ModZombieArchetypeDefinition { Id = "anim_child", Name = "CustomBodyElite", BaseZombieType = 0, ElitePoints = 1, ParentArchetypeId = "anim_parent", HealthScale = 1f, SpeedScale = 1f, Animations = null });
					plantSeed = ModContentRegistry.RegisterPlant(new ModPlantDefinition { Id = "anim_plant", Name = "CustomBodyPlant", VisualSeedType = 0, MaxHealth = 300, Cost = 50, AttackInterval = 0, ProjectileType = -1, Animations = defBindings });
				}
				Reanimation zDefAnim = MakeAnim("anim_walk"); Zombie zDef = Carrier(zDefAnim);
				Expect(ModContentRegistry.ApplyZombieArchetype(zDef, parentId) && HasTrack(zDefAnim, "anim_head_socket") && HasAttachment(zDefAnim, "anim_head_socket", "anim_idle", out attachedHead), "custom zombie definition applies body/head Animations on spawn/apply");
				Reanimation childAnim = MakeAnim("anim_walk"); Zombie childZ = Carrier(childAnim);
				Expect(ModContentRegistry.ApplyZombieArchetype(childZ, childId) && HasTrack(childAnim, "anim_head_socket") && HasAttachment(childAnim, "anim_head_socket", "anim_idle", out attachedHead), "child elite inherits parent custom Animations");
				Plant pDef = (Plant)FormatterServices.GetUninitializedObject(typeof(Plant));
				pDef.mSeedType = (SeedType)plantSeed; pDef.mModEntryFormIndex = -1; pDef.mModFormIndex = 0; pDef.mPlantHealth = 300; pDef.mPlantMaxHealth = 300;
				pDef.mBodyReanimID = MakeAnim("anim_idle", "anim_blink"); pDef.mDead = false;
				pDef.mBoard = (Board)FormatterServices.GetUninitializedObject(typeof(Board));
				ModContentRegistry.SetFormTintEnabled(false);
				bool plantInitOk = false;
				try { ModContentRegistry.InitPlant(pDef); plantInitOk = true; } catch { plantInitOk = false; }
				finally { ModContentRegistry.SetFormTintEnabled(true); }
				Expect(plantInitOk && HasTrack(pDef.mBodyReanimID, "anim_head_socket") && HasAttachment(pDef.mBodyReanimID, "anim_head_socket", "anim_idle", out attachedHead), "custom plant definition applies body/head Animations in InitPlant");

				// 回归：主体重动画必须保留 mIsAttachment=true（否则 EffectSystem 会在左上角重复更新/绘制），并在有 _ground 时选择行走层。
				Reanimation walkAnim = MakeAnim("anim_idle", "_ground"); walkAnim.mIsAttachment = true;
				Zombie walkZombie = Carrier(walkAnim); walkZombie.mBoard = (Board)FormatterServices.GetUninitializedObject(typeof(Board));
				Expect(ModEntityAnimationApi.SetBodyAnimation(walkZombie, Owner + ":walk_body", "anim_idle") && walkAnim.mIsAttachment && walkZombie.mHasGroundTrack && HasTrack(walkAnim, "anim_walk2") && HasTrack(walkAnim, "_ground") && walkAnim.mLoopType == ReanimLoopType.REANIM_LOOP,
					"zombie body replacement preserves mIsAttachment (no top-left EffectSystem ghost) and selects walk layer when _ground exists");
				Expect(ModAnimTrackApi.GetTrackRenderGroup(walkZombie, "anim_cone") == -1 && ModAnimTrackApi.GetTrackRenderGroup(walkZombie, "anim_bucket") == -1 && ModAnimTrackApi.GetTrackRenderGroup(walkZombie, "zombie_butter") == -1,
					"custom body replacement resets vanilla hidden layers so cone/bucket/butter are not shown by default");
				Expect(ModEntityAnimationApi.SetBodyAnimation(walkZombie, bodyId, "anim_idle") && walkAnim.mIsAttachment && !walkZombie.mHasGroundTrack && HasTrack(walkAnim, "anim_head_socket"),
					"body without _ground clears mHasGroundTrack so movement falls back to mVelX and still preserves mIsAttachment");

				// 回归：读档重建的僵尸只有原版基础外观，ApplyLoadedTrackRules 必须先重施自定义主体/头部附件再施加隐藏轨规则，避免读档后无头。
				Reanimation loadedAnim = MakeAnim("anim_walk"); Zombie loadedZ = Carrier(loadedAnim); loadedZ.mModZombieDefId = parentId;
				Board loadedBoard = (Board)FormatterServices.GetUninitializedObject(typeof(Board));
				loadedBoard.mZombies = new List<Zombie> { loadedZ }; loadedBoard.mPlants = null;
				var applyLoaded = typeof(ModSavePersistence).GetMethod("ApplyLoadedTrackRules", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
				bool loadedInvoked = applyLoaded != null;
				if (loadedInvoked) try { applyLoaded.Invoke(null, new object[] { loadedBoard }); } catch { loadedInvoked = false; }
				Expect(loadedInvoked && HasTrack(loadedAnim, "anim_head_socket") && HasAttachment(loadedAnim, "anim_head_socket", "anim_idle", out attachedHead),
					"save-load reapply restores custom body/attached plant head animation before TrackRules (no headless zombies after reload)");

				// 再次替换主体时旧的自定义附件被清理，新定义成为当前主体
				Expect(ModEntityAnimationApi.SetBodyAnimation(zDef, headId, "anim_idle", ReanimLoopType.REANIM_PLAY_ONCE_AND_HOLD, 24f) && HasTrack(zDefAnim, "anim_idle") && !HasTrack(zDefAnim, "anim_head_socket")
					&& zDefAnim.mLoopType == ReanimLoopType.REANIM_PLAY_ONCE_AND_HOLD && Math.Abs(zDefAnim.mAnimRate - 24f) < 0.001f && zDefAnim.mTrackInstances[0] != null && zDefAnim.mTrackInstances[1] != null && zDefAnim.mTrackInstances[2] == null, "second body replacement replaces all tracks/old attachments and applies explicit loop/rate");
			}
			catch (Exception ex) { failed++; fails.Add("exception: " + ex.GetType().Name + ": " + ex.Message); try { Console.WriteLine("[EntityAnimSelfTest] " + ex); } catch { } }
			finally
			{
				try { using (ModContext.Activate(new ModOwner(Owner, "EntityAnimSelfTest", typeof(ModEntityAnimationSelfTest).Assembly))) { ModContentRegistry.UnregisterByOwner(Owner); ModAlmanacRegistry.UnregisterByOwner(Owner); ModReanimRegistry.RemoveReanimsByOwner(Owner); } } catch { }
				if (ownEffects && effects != null) { try { effects.EffectSystemDispose(); } catch { } }
			}
			string detail = fails.Count == 0 ? "（自定义重动画轨道查询 / SetBodyAnimation僵尸与植物主体替换 / AttachAnimation自定义头部 / 原轨道与附件回收 / 定义级Animations / 子精英继承 / InitPlant与ApplyZombieArchetype集成 / 非法轨道或Id安全拒绝）" : " [failed: " + string.Join(", ", fails.ToArray()) + "]";
			theReport.AppendLine("自定义实体动画 API 自检: " + (failed == 0 ? "通过" : "失败！") + " (" + passed + " passed, " + failed + " failed)" + detail);
			return failed == 0;
		}
	}
}
