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
	/// <summary>通用重动画外观 API：整对象/分轨道状态、清零优先级、实体 KV 入档及读档回放回归。</summary>
	internal static class ModAnimationRenderSelfTest
	{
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
			anim.mDefinition = def; anim.mTrackInstances = new ReanimatorTrackInstance[names.Length];
			for (int i = 0; i < names.Length; i++) anim.mTrackInstances[i] = ReanimatorTrackInstance.GetNewReanimatorTrackInstance();
			anim.mAnimRate = 12f; anim.mLoopType = ReanimLoopType.REANIM_LOOP; anim.mFrameCount = 2;
			anim.mColorOverride = new SexyColor(255, 255, 255); anim.mExtraAdditiveColor = new SexyColor(255, 255, 255); anim.mExtraOverlayColor = new SexyColor(255, 255, 255);
			return anim;
		}
		private static Zombie NewZombie(Reanimation anim)
		{
			Zombie z = (Zombie)FormatterServices.GetUninitializedObject(typeof(Zombie));
			z.mBodyReanimID = anim; z.mDead = false; z.mBodyHealth = 500; z.mBodyMaxHealth = 500; z.ModSaveId = 101; z.mModProjectileType = -1;
			z.mModData = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
			return z;
		}
		private static Plant NewPlant(Reanimation anim)
		{
			Plant p = (Plant)FormatterServices.GetUninitializedObject(typeof(Plant));
			p.mBodyReanimID = anim; p.mDead = false; p.mPlantHealth = 300; p.mPlantMaxHealth = 300; p.ModSaveId = 201; p.mSeedType = SeedType.SEED_SUNFLOWER;
			p.mModData = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
			return p;
		}
		private static Board NewBoard()
		{
			Board b = (Board)FormatterServices.GetUninitializedObject(typeof(Board));
			b.mModData = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
			b.mPlants = new List<Plant>(); b.mZombies = new List<Zombie>(); b.mProjectiles = new List<Projectile>(); b.mCoins = new List<Coin>();
			b.mLawnMowers = new List<LawnMower>(); b.mGridItems = new List<GridItem>(); b.mModGridItems = new List<ModGridItem>(); b.mModCoins = new List<ModCoin>();
			b.mModGridCellAttributes = new Dictionary<int, int[,]>(); b.mModGridRowAttributes = new Dictionary<int, int[]>();
			b.mApp = (LawnApp)FormatterServices.GetUninitializedObject(typeof(LawnApp));
			return b;
		}
		private static ModSaveLoadedData RoundTrip(Board source)
		{
			Sexy.Buffer buf = new Sexy.Buffer();
			ModSavePersistence.WriteSection(buf, source);
			buf.SeekFront();
			return ModSavePersistence.ReadSection(buf);
		}
		internal static bool Run(StringBuilder theReport)
		{
			int passed = 0, failed = 0; List<string> fails = new List<string>();
			Action<bool, string> Expect = (ok, name) => { if (ok) passed++; else { failed++; fails.Add(name); } };
			try
			{
				// 源实体：僵尸整身 Overlay 红 0.75 + 乘法青；轨道 hair 蓝 0.5 覆写、cone 乘法橙；植物整身 Overlay 绿。
				Reanimation srcZA = MakeAnim("anim_body", "anim_hair", "anim_cone", "anim_arm");
				Zombie srcZ = NewZombie(srcZA);
				SexyColor red = new SexyColor(240, 48, 32, 255), blue = new SexyColor(32, 96, 250, 255), orange = new SexyColor(250, 150, 20, 220);
				SexyColor cyan = new SexyColor(100, 220, 255, 255), green = new SexyColor(40, 210, 90, 255);
				Expect(ModAnimationRenderApi.SetColorOverlay(srcZ, red, 0.75f), "set whole overlay");
				Expect(ModAnimationRenderApi.SetColorOverlay(srcZ, "anim_hair", blue, 0.5f), "set track overlay");
				Expect(ModAnimationRenderApi.SetMultiplyTint(srcZ, cyan), "set whole multiply");
				Expect(ModAnimationRenderApi.SetTrackMultiplyTint(srcZ, "anim_cone", orange), "set track multiply");
				Reanimation srcPA = MakeAnim("anim_idle", "anim_head_idle", "anim_blink");
				Plant srcP = NewPlant(srcPA);
				Expect(ModAnimationRenderApi.SetColorOverlay(srcP, green, 1f), "set plant whole overlay");
				Expect(srcZ.mModData.ContainsKey("pvz.render.v1") && srcP.mModData.ContainsKey("pvz.render.v1"), "API mutation writes entity persistence snapshot");
				Board srcBoard = NewBoard(); srcBoard.mZombies.Add(srcZ); srcBoard.mPlants.Add(srcP);
				ModSaveLoadedData saved = RoundTrip(srcBoard);
				Expect(saved.HadSection && saved.EntityItems.Count >= 2, "render snapshot round-trips through MOD save section");

				// 目的实体：全新对象模拟读档重建；先放脏运行态确认回放前会复位。
				Reanimation dstZA = MakeAnim("anim_body", "anim_hair", "anim_cone", "anim_arm");
				Zombie dstZ = NewZombie(dstZA); ModAnimationRenderApi.SetColorOverlay(dstZ, new SexyColor(1, 2, 3), 1f);
				Reanimation dstPA = MakeAnim("anim_idle", "anim_head_idle", "anim_blink");
				Plant dstP = NewPlant(dstPA); ModAnimationRenderApi.SetMultiplyTint(dstP, new SexyColor(5, 6, 7));
				Board dstBoard = NewBoard(); dstBoard.mZombies.Add(dstZ); dstBoard.mPlants.Add(dstP);
				ModSavePersistence.ApplyLoaded(dstBoard, saved);
				Expect(dstZ.mModRecolorEnabled && dstZ.mModRecolorColor.mRed == 240 && dstZ.mModRecolorColor.mGreen == 48 && dstZ.mModRecolorColor.mBlue == 32 && Math.Abs(dstZ.mModRecolorStrength - 0.75f) < 0.001f, "zombie whole overlay restored to zombie entry fields");
				Expect(dstZA.mModRecolorEnabled && dstZA.mModRecolorColor.R == 240 && Math.Abs(dstZA.mModRecolorStrength - 0.75f) < 0.001f, "zombie whole overlay restored to reanimation");
				ReanimatorTrackInstance hair = dstZA.mTrackInstances[1], cone = dstZA.mTrackInstances[2], arm = dstZA.mTrackInstances[3];
				Expect(hair.mModRecolorSet && hair.mModRecolorEnabled && hair.mModRecolorColor.B == 250 && Math.Abs(hair.mModRecolorStrength - 0.5f) < 0.001f, "per-track overlay restored");
				Expect(!cone.mModRecolorSet && !arm.mModRecolorSet, "non-overridden tracks inherit whole instead of stale track flag");
				Expect(dstZA.mModMultiplyTintEnabled && dstZA.mModMultiplyTintColor.mGreen == 220 && dstZA.mModMultiplyTintColor.mAlpha == 255, "whole multiply tint restored");
				Expect(cone.mModMultiplyTintSet && cone.mModMultiplyTintColor.mRed == orange.mRed && cone.mModMultiplyTintColor.mGreen == orange.mGreen && cone.mModMultiplyTintColor.mAlpha == orange.mAlpha && !hair.mModMultiplyTintSet, "per-track multiply tint restored selectively");
				Expect(dstPA.mModRecolorEnabled && dstPA.mModRecolorColor.G == 210 && !dstPA.mModMultiplyTintEnabled, "plant overlay restored and stale multiply removed");
				bool overlay; SexyColor tc; float ts;
				Expect(ModAnimationRenderApi.TryGetTrackColorOverlay(dstZ, "anim_hair", out overlay, out tc, out ts) && tc.mBlue == 250, "restored state readable through public query");

				// 清除后快照应移除；用新档覆盖旧快照，不让已清除颜色在下次读档复活。
				Expect(ModAnimationRenderApi.ClearAllColorEffects(srcZ) && !srcZ.mModData.ContainsKey("pvz.render.v1"), "clear removes zombie render snapshot");
				ModSaveLoadedData cleared = RoundTrip(srcBoard);
				Reanimation clearZA = MakeAnim("anim_body", "anim_hair", "anim_cone", "anim_arm"); Zombie clearZ = NewZombie(clearZA);
				ModAnimationRenderApi.SetColorOverlay(clearZ, new SexyColor(9, 8, 7), 1f);
				Board clearBoard = NewBoard(); clearBoard.mZombies.Add(clearZ);
				// 此轮仅保存植物快照；重新加入清除了外观的僵尸，不应有该僵尸快照。
				srcBoard.mZombies.Clear(); srcBoard.mZombies.Add(srcZ); cleared = RoundTrip(srcBoard);
				ModSavePersistence.ApplyLoaded(clearBoard, cleared);
				Expect(clearZ.mModRecolorEnabled && clearZ.mModRecolorColor.mRed == 9 && clearZ.mModRecolorColor.mGreen == 8, "absence of snapshot leaves runtime/OnSpawn appearance untouched");
				Expect(srcP.mModData.ContainsKey("pvz.render.v1"), "other entity snapshot remains independent");
			}
			catch (Exception ex) { failed++; fails.Add("exception: " + ex); }
			string detail = fails.Count == 0 ? "（整对象/分轨道 Overlay 与 MultiplyTint 入档、清零优先级、实体 KV 往返、读档回放/脏状态清除/独立保留）" : " [failed: " + string.Join(", ", fails.ToArray()) + "]";
			theReport.AppendLine("重动画着色持久化自检: " + (failed == 0 ? "通过" : "失败！") + " (" + passed + " passed, " + failed + " failed)" + detail);
			return failed == 0;
		}
	}
}
