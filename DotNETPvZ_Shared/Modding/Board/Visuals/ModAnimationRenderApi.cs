using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Lawn;
using Microsoft.Xna.Framework;
using Sexy;
using Sexy.TodLib;

namespace Lawn.Modding
{
	/// <summary>
	/// 通用重动画外观 API：支持任意持有 Reanimation 的动画对象与分轨道控制。
	/// 两类非破坏性着色：
	/// 1) Overlay：GPU 像素着色，保留原贴图 alpha/轮廓，把 RGB 按强度渐变到任意目标色（不读回、不替换纹理）；
	/// 2) MultiplyTint：原版乘法染色语义（原贴图 × 颜色），但可整动画或按轨道覆盖原版逐帧 mColorOverride，
	///    不会被 Zombie.DrawReanim 后续写入覆盖；轨道优先于整动画，清轨道覆盖后继承整动画/原版颜色。
	/// 作用对象：Zombie、Plant、Projectile 的附件重动画、GridItem、LawnMower/Coin/UI/过场等任何含 Reanimation 字段的对象，
	/// 也可直接传 Reanimation；自动包含附件子重动画。运行时真源在实例上，回池自动清零；
	/// 对 Zombie/Plant/Projectile/Coin/LawnMower/GridItem/ModGridItem/ModCoin 的每次修改还会自动快照到实体 KV，
	/// 随 MOD 段存读档，并在 ApplyLoaded 后自动回放（直接 Reanimation/无持久载体的 UI 对象不入档）。
	/// </summary>
	public static class ModAnimationRenderApi
	{
		private static SexyColor ClampColor(SexyColor c)
		{
			return new SexyColor(Math.Max(0, Math.Min(255, c.mRed)), Math.Max(0, Math.Min(255, c.mGreen)), Math.Max(0, Math.Min(255, c.mBlue)), Math.Max(0, Math.Min(255, c.mAlpha)), false);
		}
		private static Color ToXna(SexyColor c) { return new Color(c.mRed, c.mGreen, c.mBlue, 255); }
		private static float ClampStrength(float s) { return float.IsNaN(s) ? 0f : Math.Max(0f, Math.Min(1f, s)); }

		// ===================== Board 存档内运行态快照（自动） =====================
		// 外观仍以实体/重动画实例为运行时真源；每次修改同步到实体 KV（随原版+MOD 段存读档自动往返）。
		// 读档重建实体后，在 ApplyLoaded 的统一管线里重置目标重动画再回放，避免 Reset/池化清空后失效。
		// 直接传 Reanimation、无 mModData 的纯 UI 对象不入档；Zombie/Plant/Projectile/Coin/LawnMower/GridItem/ModGridItem/ModCoin 自动持久化。
		private const string SaveOwner = "pvz.render.v1";
		private const string SaveKey = "animations";
		private const int SaveFormatVersion = 1;
		private const int MaxSavedAnimations = 256;
		private const int MaxSavedTracksPerAnim = 512;

		private static void PersistAppearance(object entity)
		{
			try
			{
				bool valid; string description;
				Dictionary<string, Dictionary<string, string>> store = ModSavePersistence.GetEntityStore(entity, false, out valid, out description);
				if (!valid || store == null) return;
				List<Reanimation> anims = ModAnimTrackApi.ResolveReanimations(entity);
				if (anims.Count == 0) { store.Remove(SaveOwner); return; }
				bool any = false;
				using (MemoryStream ms = new MemoryStream())
				{
					using (BinaryWriter bw = new BinaryWriter(ms, Encoding.UTF8, true))
					{
						bw.Write(SaveFormatVersion);
						bw.Write(anims.Count);
						for (int a = 0; a < anims.Count; a++)
						{
							Reanimation anim = anims[a];
							Color rc = anim.mModRecolorColor; SexyColor mc = anim.mModMultiplyTintColor;
							bw.Write((int)anim.mReanimationType);
							bw.Write(anim.mModRecolorEnabled); bw.Write(rc.R); bw.Write(rc.G); bw.Write(rc.B); bw.Write(anim.mModRecolorStrength);
							bw.Write(anim.mModMultiplyTintEnabled); bw.Write((byte)mc.mRed); bw.Write((byte)mc.mGreen); bw.Write((byte)mc.mBlue); bw.Write((byte)mc.mAlpha);
							if (anim.mModRecolorEnabled || anim.mModMultiplyTintEnabled) any = true;
							ReanimatorTrackInstance[] tis = anim.mTrackInstances;
							int n = tis == null || anim.mDefinition == null ? 0 : Math.Min((int)anim.mDefinition.mTrackCount, tis.Length);
							int overrideCount = 0;
							for (int i = 0; i < n; i++)
							{
								ReanimatorTrackInstance ti = tis[i];
								if (ti != null && (ti.mModRecolorSet || ti.mModMultiplyTintSet)) overrideCount++;
							}
							bw.Write(overrideCount);
							for (int i = 0; i < n; i++)
							{
								ReanimatorTrackInstance ti = tis[i];
								if (ti == null || (!ti.mModRecolorSet && !ti.mModMultiplyTintSet)) continue;
								string tn = anim.mDefinition.mTracks[i] != null ? anim.mDefinition.mTracks[i].mName : null;
								bw.Write(tn ?? string.Empty);
								bw.Write(ti.mModRecolorSet);
								Color trc = ti.mModRecolorColor; SexyColor tmc = ti.mModMultiplyTintColor;
								bw.Write(ti.mModRecolorEnabled); bw.Write(trc.R); bw.Write(trc.G); bw.Write(trc.B); bw.Write(ti.mModRecolorStrength);
								bw.Write(ti.mModMultiplyTintSet); bw.Write((byte)tmc.mRed); bw.Write((byte)tmc.mGreen); bw.Write((byte)tmc.mBlue); bw.Write((byte)tmc.mAlpha);
								any = true;
							}
						}
					}
					if (!any) { store.Remove(SaveOwner); return; }
					store[SaveOwner] = new Dictionary<string, string>(StringComparer.Ordinal) { { SaveKey, Convert.ToBase64String(ms.ToArray()) } };
				}
			}
			catch (Exception ex) { ModDiagnostics.Log("AnimationRender", "持久化外观快照失败（运行态不受影响）: " + ex.Message); }
		}

		private static void ResetRuntimeAppearance(object entity, List<Reanimation> anims)
		{
			Zombie z = entity as Zombie;
			if (z != null) { z.mModRecolorEnabled = false; z.mModRecolorColor = new SexyColor(Color.White); z.mModRecolorStrength = 0f; }
			for (int a = 0; a < anims.Count; a++)
			{
				Reanimation anim = anims[a];
				anim.mModRecolorEnabled = false; anim.mModRecolorColor = Color.White; anim.mModRecolorStrength = 0f;
				anim.mModMultiplyTintEnabled = false; anim.mModMultiplyTintColor = new SexyColor(Color.White);
				ClearOverlayTrackFlags(anim); ClearMultiplyTrackFlags(anim);
			}
		}

		private static bool RestoreEntityAppearance(object entity)
		{
			try
			{
				bool valid; string description;
				Dictionary<string, Dictionary<string, string>> store = ModSavePersistence.GetEntityStore(entity, false, out valid, out description);
				if (!valid || store == null) return false;
				Dictionary<string, string> saved;
				if (!store.TryGetValue(SaveOwner, out saved) || saved == null) return false;
				string encoded;
				if (!saved.TryGetValue(SaveKey, out encoded) || string.IsNullOrEmpty(encoded)) { store.Remove(SaveOwner); return false; }
				byte[] bytes = Convert.FromBase64String(encoded);
				List<Reanimation> anims = ModAnimTrackApi.ResolveReanimations(entity);
				ResetRuntimeAppearance(entity, anims);
				using (BinaryReader br = new BinaryReader(new MemoryStream(bytes), Encoding.UTF8))
				{
					int version = br.ReadInt32(); if (version != SaveFormatVersion) return false;
					int count = br.ReadInt32(); if (count < 0 || count > MaxSavedAnimations) return false;
					for (int a = 0; a < count; a++)
					{
						int savedType = br.ReadInt32();
						bool recEn = br.ReadBoolean(); byte rr = br.ReadByte(), rg = br.ReadByte(), rb = br.ReadByte(); float rs = br.ReadSingle();
						bool mulEn = br.ReadBoolean(); byte mr = br.ReadByte(), mg = br.ReadByte(), mb = br.ReadByte(), ma = br.ReadByte();
						int trackCount = br.ReadInt32(); if (trackCount < 0 || trackCount > MaxSavedTracksPerAnim) return false;
						Reanimation target = a < anims.Count ? anims[a] : null;
						bool match = target != null && (int)target.mReanimationType == savedType;
						if (match)
						{
							target.mModRecolorEnabled = recEn; target.mModRecolorColor = new Color(rr, rg, rb, (byte)255); target.mModRecolorStrength = ClampStrength(rs);
							target.mModMultiplyTintEnabled = mulEn; target.mModMultiplyTintColor = new SexyColor(mr, mg, mb, ma, false);
						}
						for (int t = 0; t < trackCount; t++)
						{
							string tn = br.ReadString(); bool recSet = br.ReadBoolean();
							bool trEn = br.ReadBoolean(); byte trr = br.ReadByte(), trg = br.ReadByte(), trb = br.ReadByte(); float trs = br.ReadSingle();
							bool mulSet = br.ReadBoolean(); byte tmr = br.ReadByte(), tmg = br.ReadByte(), tmb = br.ReadByte(), tma = br.ReadByte();
							if (!match || target.mTrackInstances == null || target.mDefinition == null) continue;
							int n = Math.Min((int)target.mDefinition.mTrackCount, target.mTrackInstances.Length);
							for (int i = 0; i < n; i++)
							{
								ReanimatorTrackInstance ti = target.mTrackInstances[i];
								string cur = target.mDefinition.mTracks[i] != null ? target.mDefinition.mTracks[i].mName : null;
								if (ti == null || cur == null || !string.Equals(cur, tn, StringComparison.OrdinalIgnoreCase)) continue;
								ti.mModRecolorSet = recSet; ti.mModRecolorEnabled = trEn; ti.mModRecolorColor = new Color(trr, trg, trb, (byte)255); ti.mModRecolorStrength = ClampStrength(trs);
								ti.mModMultiplyTintSet = mulSet; ti.mModMultiplyTintColor = new SexyColor(tmr, tmg, tmb, tma, false);
								break;
							}
						}
					}
				}
				// 僵尸每帧 DrawReanim 会以实例字段同步整身默认值；从刚回放的主体重动画恢复该入口字段。
				Zombie z = entity as Zombie;
				if (z != null && z.mBodyReanimID != null)
				{
					z.mModRecolorEnabled = z.mBodyReanimID.mModRecolorEnabled;
					z.mModRecolorColor = new SexyColor(z.mBodyReanimID.mModRecolorColor.R, z.mBodyReanimID.mModRecolorColor.G, z.mBodyReanimID.mModRecolorColor.B, 255);
					z.mModRecolorStrength = z.mBodyReanimID.mModRecolorStrength;
				}
				return true;
			}
			catch (Exception ex) { ModDiagnostics.Log("AnimationRender", "还原外观快照失败（寄存留待人工处理）: " + ex.Message); return false; }
		}

		/// <summary>由 ModSavePersistence.ApplyLoaded 在重建实体、附件及定义级轨道规则后调用；返回成功还原的实体数。</summary>
		internal static int RestoreSavedAppearances(Board theBoard)
		{
			if (theBoard == null) return 0;
			int n = 0;
			try
			{
				if (theBoard.mZombies != null) for (int i = 0; i < theBoard.mZombies.Count; i++) if (theBoard.mZombies[i] != null && RestoreEntityAppearance(theBoard.mZombies[i])) n++;
				if (theBoard.mPlants != null) for (int i = 0; i < theBoard.mPlants.Count; i++) if (theBoard.mPlants[i] != null && RestoreEntityAppearance(theBoard.mPlants[i])) n++;
				if (theBoard.mProjectiles != null) for (int i = 0; i < theBoard.mProjectiles.Count; i++) if (theBoard.mProjectiles[i] != null && RestoreEntityAppearance(theBoard.mProjectiles[i])) n++;
				if (theBoard.mCoins != null) for (int i = 0; i < theBoard.mCoins.Count; i++) if (theBoard.mCoins[i] != null && RestoreEntityAppearance(theBoard.mCoins[i])) n++;
				if (theBoard.mLawnMowers != null) for (int i = 0; i < theBoard.mLawnMowers.Count; i++) if (theBoard.mLawnMowers[i] != null && RestoreEntityAppearance(theBoard.mLawnMowers[i])) n++;
				if (theBoard.mGridItems != null) for (int i = 0; i < theBoard.mGridItems.Count; i++) if (theBoard.mGridItems[i] != null && RestoreEntityAppearance(theBoard.mGridItems[i])) n++;
				if (theBoard.mModGridItems != null) for (int i = 0; i < theBoard.mModGridItems.Count; i++) if (theBoard.mModGridItems[i] != null && RestoreEntityAppearance(theBoard.mModGridItems[i])) n++;
				if (theBoard.mModCoins != null) for (int i = 0; i < theBoard.mModCoins.Count; i++) if (theBoard.mModCoins[i] != null && RestoreEntityAppearance(theBoard.mModCoins[i])) n++;
			}
			catch (Exception ex) { ModDiagnostics.Log("AnimationRender", "批量还原外观快照异常: " + ex.Message); }
			return n;
		}

		/// <summary>当前图形后端是否成功加载了 Overlay 重着色着色器；false 时 MultiplyTint 仍可使用，Overlay 退回原色。</summary>
		public static bool IsColorOverlaySupported
		{
			get { try { return Graphics.gPrimitiveBatch != null && Graphics.gPrimitiveBatch.ModRecolorAvailable; } catch { return false; } }
		}
		public static string ColorOverlayBackendDiagnostic
		{
			get { try { return Graphics.gPrimitiveBatch != null ? Graphics.gPrimitiveBatch.ModRecolorDiagnostic : "primitiveBatch=null"; } catch (Exception ex) { return "diagnostic error:" + ex.Message; } }
		}
		/// <summary>实体当前解析到的重动画数量（含附件链去重）；0 表示该对象无可用重动画字段或为 null。</summary>
		public static int GetAnimationCount(object entity) { try { return ModAnimTrackApi.ResolveReanimations(entity).Count; } catch { return 0; } }

		// ===================== Overlay：GPU 保轮廓颜色覆盖 =====================
		/// <summary>整对象设置 Overlay；清除其所有轨道 Overlay 例外，使所有轨道统一为指定颜色/强度。</summary>
		public static bool SetColorOverlay(object entity, SexyColor color, float strength = 1f)
		{
			try
			{
				List<Reanimation> anims = ModAnimTrackApi.ResolveReanimations(entity); if (anims.Count == 0) return false;
				Color xc = ToXna(color); float s = ClampStrength(strength);
				// Zombie.DrawReanim 每帧会把实例上的整身参数同步到重动画（兼容原版逐帧重写 mColorOverride 的流程）；
				// 因此僵尸整对象 API 必须同时写实例字段，分轨道例外仍只存轨道实例、不会被覆盖。
				Zombie z = entity as Zombie;
				if (z != null) { z.mModRecolorEnabled = true; z.mModRecolorColor = ClampColor(color); z.mModRecolorStrength = s; }
				for (int a = 0; a < anims.Count; a++)
				{
					Reanimation anim = anims[a]; anim.mModRecolorEnabled = true; anim.mModRecolorColor = xc; anim.mModRecolorStrength = s;
					ClearOverlayTrackFlags(anim);
				}
				PersistAppearance(entity);
				return true;
			}
			catch { return false; }
		}
		public static bool SetColorOverlay(object entity, byte r, byte g, byte b, float strength = 1f) { return SetColorOverlay(entity, new SexyColor(r, g, b, 255), strength); }
		/// <summary>按精确轨道名设置 Overlay（大小写不敏感）；未命中的轨道继续继承整对象 Overlay/原色。</summary>
		public static bool SetColorOverlay(object entity, string trackName, SexyColor color, float strength = 1f)
		{
			return SetOverlayTracks(entity, trackName, false, color, strength);
		}
		/// <summary>按轨道名前缀设置 Overlay，例如 "zombie_polevaulter_" 或 "anim_head"；适合装甲/头部/同类部件批量控制。</summary>
		public static bool SetColorOverlayByPrefix(object entity, string trackPrefix, SexyColor color, float strength = 1f)
		{
			return SetOverlayTracks(entity, trackPrefix, true, color, strength);
		}
		private static bool SetOverlayTracks(object entity, string nameOrPrefix, bool prefix, SexyColor color, float strength)
		{
			try
			{
				if (string.IsNullOrEmpty(nameOrPrefix)) return false;
				Color xc = ToXna(color); float s = ClampStrength(strength); bool any = false;
				foreach (Reanimation anim in ModAnimTrackApi.ResolveReanimations(entity))
				{
					ReanimatorTrackInstance[] tis = anim.mTrackInstances; if (tis == null) continue;
					int n = Math.Min((int)anim.mDefinition.mTrackCount, tis.Length);
					for (int i = 0; i < n; i++)
					{
						ReanimatorTrackInstance ti = tis[i]; if (ti == null) continue;
						string tn = anim.mDefinition.mTracks[i] != null ? anim.mDefinition.mTracks[i].mName : null;
						if (tn == null || (prefix ? !tn.StartsWith(nameOrPrefix, StringComparison.OrdinalIgnoreCase) : !string.Equals(tn, nameOrPrefix, StringComparison.OrdinalIgnoreCase))) continue;
						ti.mModRecolorSet = true; ti.mModRecolorEnabled = true; ti.mModRecolorColor = xc; ti.mModRecolorStrength = s; any = true;
					}
				}
				if (any) PersistAppearance(entity);
				return any;
			}
			catch { return false; }
		}
		private static void ClearOverlayTrackFlags(Reanimation anim)
		{
			ReanimatorTrackInstance[] tis = anim.mTrackInstances; if (tis == null) return;
			int n = Math.Min((int)anim.mDefinition.mTrackCount, tis.Length);
			for (int i = 0; i < n; i++) if (tis[i] != null) tiReset(tis[i]);
		}
		private static void tiReset(ReanimatorTrackInstance ti) { ti.mModRecolorSet = false; ti.mModRecolorEnabled = false; ti.mModRecolorColor = Microsoft.Xna.Framework.Color.White; ti.mModRecolorStrength = 0f; }
		private static void ClearMultiplyTrackFlags(Reanimation anim)
		{
			ReanimatorTrackInstance[] tis = anim.mTrackInstances; if (tis == null) return;
			int n = Math.Min((int)anim.mDefinition.mTrackCount, tis.Length);
			for (int i = 0; i < n; i++) if (tis[i] != null) { tis[i].mModMultiplyTintSet = false; tis[i].mModMultiplyTintColor = new SexyColor(Microsoft.Xna.Framework.Color.White); }
		}
		/// <summary>清除整个对象的 Overlay（包括所有分轨道覆盖）；对象自己的普通原版/MultiplyTint 外观不受影响。</summary>
		public static bool ClearColorOverlay(object entity)
		{
			try
			{
				List<Reanimation> anims = ModAnimTrackApi.ResolveReanimations(entity); if (anims.Count == 0) return false;
				Zombie z = entity as Zombie;
				if (z != null) { z.mModRecolorEnabled = false; z.mModRecolorStrength = 0f; z.mModRecolorColor = new SexyColor(Color.White); }
				for (int a = 0; a < anims.Count; a++)
				{
					Reanimation anim = anims[a]; anim.mModRecolorEnabled = false; anim.mModRecolorStrength = 0f; anim.mModRecolorColor = Microsoft.Xna.Framework.Color.White; ClearOverlayTrackFlags(anim);
				}
				PersistAppearance(entity);
				return true;
			}
			catch { return false; }
		}
		/// <summary>只撤销指定精确轨道的 Overlay 例外；该轨道重新继承整对象 Overlay（若有）或显示原贴图。</summary>
		public static bool ClearTrackColorOverlay(object entity, string trackName) { return ClearTrackColorOverlayCore(entity, trackName, false); }
		public static bool ClearTrackColorOverlayByPrefix(object entity, string trackPrefix) { return ClearTrackColorOverlayCore(entity, trackPrefix, true); }
		private static bool ClearTrackColorOverlayCore(object entity, string nameOrPrefix, bool prefix)
		{
			try
			{
				if (string.IsNullOrEmpty(nameOrPrefix)) return false; bool any = false;
				foreach (Reanimation anim in ModAnimTrackApi.ResolveReanimations(entity))
				{
					ReanimatorTrackInstance[] tis = anim.mTrackInstances; if (tis == null) continue;
					int n = Math.Min((int)anim.mDefinition.mTrackCount, tis.Length);
					for (int i = 0; i < n; i++)
					{
						ReanimatorTrackInstance ti = tis[i]; if (ti == null || !ti.mModRecolorSet) continue;
						string tn = anim.mDefinition.mTracks[i] != null ? anim.mDefinition.mTracks[i].mName : null;
						if (tn == null || (prefix ? !tn.StartsWith(nameOrPrefix, StringComparison.OrdinalIgnoreCase) : !string.Equals(tn, nameOrPrefix, StringComparison.OrdinalIgnoreCase))) continue;
						tiReset(ti); any = true;
					}
				}
				if (any) PersistAppearance(entity);
				return any;
			}
			catch { return false; }
		}
		/// <summary>查询整对象 Overlay 默认值（不解析轨道例外）。</summary>
		public static bool TryGetColorOverlay(object entity, out SexyColor color, out float strength)
		{
			color = default(SexyColor); strength = 0f;
			try
			{
				foreach (Reanimation anim in ModAnimTrackApi.ResolveReanimations(entity))
				{
					if (!anim.mModRecolorEnabled) continue;
					Color c = anim.mModRecolorColor; color = new SexyColor(c.R, c.G, c.B, 255); strength = anim.mModRecolorStrength; return true;
				}
			}
			catch { }
			return false;
		}
		/// <summary>查询某精确轨道实际生效的 Overlay（含整对象继承），未设置/原色返回false。</summary>
		public static bool TryGetTrackColorOverlay(object entity, string trackName, out bool enabled, out SexyColor color, out float strength)
		{
			enabled = false; color = default(SexyColor); strength = 0f;
			try
			{
				foreach (Reanimation anim in ModAnimTrackApi.ResolveReanimations(entity))
				{
					ReanimatorTrackInstance[] tis = anim.mTrackInstances; if (tis == null) continue;
					int n = Math.Min((int)anim.mDefinition.mTrackCount, tis.Length);
					for (int i = 0; i < n; i++)
					{
						ReanimatorTrackInstance ti = tis[i]; if (ti == null || anim.mDefinition.mTracks[i] == null || !string.Equals(anim.mDefinition.mTracks[i].mName, trackName, StringComparison.OrdinalIgnoreCase)) continue;
						bool en = ti.mModRecolorSet ? ti.mModRecolorEnabled : anim.mModRecolorEnabled;
						Color c = ti.mModRecolorSet ? ti.mModRecolorColor : anim.mModRecolorColor;
						float s = ti.mModRecolorSet ? ti.mModRecolorStrength : anim.mModRecolorStrength;
						enabled = en; color = new SexyColor(c.R, c.G, c.B, 255); strength = s; return en;
					}
				}
			}
			catch { }
			return false;
		}

		// ===================== MultiplyTint：原版乘法染色 + 分轨道覆盖 =====================
		/// <summary>
		/// 整对象设置 MOD 乘法染色（原贴图 × 颜色，保留贴图明暗；类似原版 mColorOverride），
		/// 优先于精神控制/冰冻/受击等逐帧写入，且清除各轨道乘法覆盖。
		/// </summary>
		public static bool SetMultiplyTint(object entity, SexyColor color)
		{
			try
			{
				List<Reanimation> anims = ModAnimTrackApi.ResolveReanimations(entity); if (anims.Count == 0) return false;
				SexyColor c = ClampColor(color);
				for (int a = 0; a < anims.Count; a++) { Reanimation anim = anims[a]; anim.mModMultiplyTintEnabled = true; anim.mModMultiplyTintColor = c; ClearMultiplyTrackFlags(anim); }
				PersistAppearance(entity);
				return true;
			}
			catch { return false; }
		}
		/// <summary>按精确轨道名设置原版语义乘法染色，仅影响匹配轨道；其它轨道保持原版/整对象乘法染色。</summary>
		public static bool SetTrackMultiplyTint(object entity, string trackName, SexyColor color) { return SetMultiplyTracks(entity, trackName, false, color); }
		public static bool SetMultiplyTintByPrefix(object entity, string trackPrefix, SexyColor color) { return SetMultiplyTracks(entity, trackPrefix, true, color); }
		private static bool SetMultiplyTracks(object entity, string nameOrPrefix, bool prefix, SexyColor color)
		{
			try
			{
				if (string.IsNullOrEmpty(nameOrPrefix)) return false; SexyColor c = ClampColor(color); bool any = false;
				foreach (Reanimation anim in ModAnimTrackApi.ResolveReanimations(entity))
				{
					ReanimatorTrackInstance[] tis = anim.mTrackInstances; if (tis == null) continue;
					int n = Math.Min((int)anim.mDefinition.mTrackCount, tis.Length);
					for (int i = 0; i < n; i++)
					{
						ReanimatorTrackInstance ti = tis[i]; if (ti == null) continue;
						string tn = anim.mDefinition.mTracks[i] != null ? anim.mDefinition.mTracks[i].mName : null;
						if (tn == null || (prefix ? !tn.StartsWith(nameOrPrefix, StringComparison.OrdinalIgnoreCase) : !string.Equals(tn, nameOrPrefix, StringComparison.OrdinalIgnoreCase))) continue;
						ti.mModMultiplyTintSet = true; ti.mModMultiplyTintColor = c; any = true;
					}
				}
				if (any) PersistAppearance(entity);
				return any;
			}
			catch { return false; }
		}
		/// <summary>清除整对象 MOD 乘法染色及所有轨道例外，恢复原版 mColorOverride/精神状态/冰冻等染色。</summary>
		public static bool ClearMultiplyTint(object entity)
		{
			try
			{
				List<Reanimation> anims = ModAnimTrackApi.ResolveReanimations(entity); if (anims.Count == 0) return false;
				for (int a = 0; a < anims.Count; a++) { Reanimation anim = anims[a]; anim.mModMultiplyTintEnabled = false; anim.mModMultiplyTintColor = new SexyColor(Microsoft.Xna.Framework.Color.White); ClearMultiplyTrackFlags(anim); }
				PersistAppearance(entity);
				return true;
			}
			catch { return false; }
		}
		public static bool ClearTrackMultiplyTint(object entity, string trackName) { return ClearMultiplyTracks(entity, trackName, false); }
		public static bool ClearTintOverrideByPrefix(object entity, string trackPrefix) { return ClearMultiplyTracks(entity, trackPrefix, true); }
		private static bool ClearMultiplyTracks(object entity, string nameOrPrefix, bool prefix)
		{
			try
			{
				if (string.IsNullOrEmpty(nameOrPrefix)) return false; bool any = false;
				foreach (Reanimation anim in ModAnimTrackApi.ResolveReanimations(entity))
				{
					ReanimatorTrackInstance[] tis = anim.mTrackInstances; if (tis == null) continue;
					int n = Math.Min((int)anim.mDefinition.mTrackCount, tis.Length);
					for (int i = 0; i < n; i++)
					{
						ReanimatorTrackInstance ti = tis[i]; if (ti == null || !ti.mModMultiplyTintSet) continue;
						string tn = anim.mDefinition.mTracks[i] != null ? anim.mDefinition.mTracks[i].mName : null;
						if (tn == null || (prefix ? !tn.StartsWith(nameOrPrefix, StringComparison.OrdinalIgnoreCase) : !string.Equals(tn, nameOrPrefix, StringComparison.OrdinalIgnoreCase))) continue;
						ti.mModMultiplyTintSet = false; ti.mModMultiplyTintColor = new SexyColor(Microsoft.Xna.Framework.Color.White); any = true;
					}
				}
				if (any) PersistAppearance(entity);
				return any;
			}
			catch { return false; }
		}
		public static bool TryGetMultiplyTint(object entity, out SexyColor color)
		{
			color = default(SexyColor);
			try { foreach (Reanimation anim in ModAnimTrackApi.ResolveReanimations(entity)) if (anim.mModMultiplyTintEnabled) { color = anim.mModMultiplyTintColor; return true; } } catch { }
			return false;
		}
		public static bool TryGetTrackMultiplyTint(object entity, string trackName, out bool enabled, out SexyColor color)
		{
			enabled = false; color = default(SexyColor);
			try
			{
				foreach (Reanimation anim in ModAnimTrackApi.ResolveReanimations(entity))
				{
					ReanimatorTrackInstance[] tis = anim.mTrackInstances; if (tis == null) continue;
					int n = Math.Min((int)anim.mDefinition.mTrackCount, tis.Length);
					for (int i = 0; i < n; i++)
					{
						ReanimatorTrackInstance ti = tis[i]; if (ti == null || anim.mDefinition.mTracks[i] == null || !string.Equals(anim.mDefinition.mTracks[i].mName, trackName, StringComparison.OrdinalIgnoreCase)) continue;
						enabled = ti.mModMultiplyTintSet || anim.mModMultiplyTintEnabled;
						color = ti.mModMultiplyTintSet ? ti.mModMultiplyTintColor : anim.mModMultiplyTintColor; return enabled;
					}
				}
			}
			catch { }
			return false;
		}
		/// <summary>清除对象上两类 MOD 外观（Overlay + 乘法染色），恢复纯原版。</summary>
		public static bool ClearAllColorEffects(object entity) { bool a = ClearColorOverlay(entity); bool b = ClearMultiplyTint(entity); return a || b; }

	}

}
